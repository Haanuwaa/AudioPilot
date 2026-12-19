package main

import (
	"bufio"
	"bytes"
	"context"
	"crypto/rand"
	"crypto/sha256"
	"encoding/binary"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"io/fs"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"time"

	"github.com/theupdateframework/go-tuf/v2/metadata/trustedmetadata"
	"golang.org/x/sys/windows"
)

const journalLimit = 64 * 1024 * 1024
const recordLimit = 196608
const journalCommit uint32 = 0x41505431

var journalCompactThreshold int64 = 4 * 1024 * 1024

type trustRecord struct {
	Sequence int64  `json:"sequence"`
	Role     string `json:"role"`
	Data     []byte `json:"data"`
	Previous string `json:"previous"`
}
type trustStore struct {
	file     *os.File
	path     string
	header   []byte
	roots    [][]byte
	latest   map[string][]byte
	sequence int64
	last     string
	size     int64
	fatal    error
	// Test-only fault boundary; never configured from IPC or the environment.
	fault func(string) error
}

func (s *trustStore) close() error {
	if s == nil || s.file == nil {
		return nil
	}
	err := s.file.Close()
	s.file = nil
	return err
}

func openTrustStore(cache, pin string, bootstrap []byte) (*trustStore, error) {
	cache = filepath.Clean(cache)
	anchorPath := cache + ".anchor"
	if _, err := safePath(anchorPath); err != nil {
		return nil, err
	}
	anchor, anchorErr := boundedRead(anchorPath, 128)
	anchored := anchorErr == nil
	if anchorErr != nil && !os.IsNotExist(anchorErr) {
		return nil, anchorErr
	}
	if anchored && string(anchor) != pin {
		return nil, errors.New("TUF cache anchor belongs to another bootstrap")
	}
	_, err := os.Stat(cache)
	fresh := os.IsNotExist(err)
	if err != nil && !fresh {
		return nil, err
	}
	if fresh && anchored {
		return nil, errors.New("initialized TUF cache directory is missing")
	}
	header := []byte("AudioPilot TUF trust journal 1\n" + pin + "\n")
	if fresh {
		if err = initializeTrustStoreDirectory(cache, header, bootstrap); err != nil {
			return nil, err
		}
	}
	if err = protectTrustDirectory(cache); err != nil {
		return nil, err
	}
	path := filepath.Join(cache, "trust.journal")
	if _, err = safePath(path); err != nil {
		return nil, err
	}
	handle, err := openJournalHandleWithRetry(path, windows.OPEN_EXISTING)
	if err != nil {
		return nil, err
	}
	s := &trustStore{file: os.NewFile(uintptr(handle), path), path: path, header: header, latest: map[string][]byte{}}
	ok := false
	defer func() {
		if !ok {
			_ = s.close()
		}
	}()
	if err = s.replay(header, bootstrap); err != nil {
		return nil, err
	}
	if !anchored {
		if s.sequence != 1 || !bytes.Equal(s.latest["root"], bootstrap) {
			return nil, errors.New("initialized TUF cache anchor is missing")
		}
		if err = writeCacheAnchor(anchorPath, []byte(pin)); err != nil {
			return nil, err
		}
	}
	ok = true
	return s, nil
}

func openJournalHandleWithRetry(path string, disposition uint32) (windows.Handle, error) {
	var err error
	for attempt := 0; attempt < 8; attempt++ {
		handle, openErr := openJournalHandle(path, disposition)
		if openErr == nil || !isTransientWindowsFileError(openErr) {
			return handle, openErr
		}
		err = openErr
		time.Sleep(time.Duration(40*(attempt+1)) * time.Millisecond)
	}
	return 0, err
}

func openJournalHandle(path string, disposition uint32) (windows.Handle, error) {
	name, err := windows.UTF16PtrFromString(path)
	if err != nil {
		return 0, err
	}
	handle, err := windows.CreateFile(name, windows.GENERIC_READ|windows.GENERIC_WRITE, 0, nil, disposition, windows.FILE_ATTRIBUTE_NORMAL|windows.FILE_FLAG_WRITE_THROUGH|windows.FILE_FLAG_OPEN_REPARSE_POINT, 0)
	if err != nil {
		return 0, err
	}
	var identity windows.ByHandleFileInformation
	if err = windows.GetFileInformationByHandle(handle, &identity); err != nil || identity.NumberOfLinks != 1 || identity.FileAttributes&windows.FILE_ATTRIBUTE_REPARSE_POINT != 0 {
		_ = windows.CloseHandle(handle)
		return 0, errors.New("TUF journal must be an unlinked regular file")
	}
	return handle, nil
}

func initializeTrustStoreDirectory(cache string, header, bootstrap []byte) error {
	parent := filepath.Dir(cache)
	if err := os.MkdirAll(parent, 0700); err != nil {
		return err
	}
	stageDir, err := os.MkdirTemp(parent, filepath.Base(cache)+".init-*")
	if err != nil {
		return err
	}
	renamed := false
	defer func() {
		if !renamed {
			_ = os.RemoveAll(stageDir)
		}
	}()
	if err = protectTrustDirectory(stageDir); err != nil {
		return err
	}
	journalPath := filepath.Join(stageDir, "trust.journal")
	if _, err = safePath(journalPath); err != nil {
		return err
	}
	handle, err := openJournalHandle(journalPath, windows.CREATE_NEW)
	if err != nil {
		return err
	}
	stageStore := &trustStore{file: os.NewFile(uintptr(handle), journalPath), latest: map[string][]byte{}}
	writeErr := func() error {
		defer stageStore.file.Close()
		if _, err := stageStore.file.Write(header); err != nil {
			return err
		}
		if err := stageStore.file.Sync(); err != nil {
			return err
		}
		stageStore.size = int64(len(header))
		return stageStore.append("root", bootstrap)
	}()
	if writeErr != nil {
		return writeErr
	}
	if err = renameWithRetry(stageDir, cache); err != nil {
		return err
	}
	renamed = true
	return nil
}

func isTransientWindowsFileError(err error) bool {
	return errors.Is(err, windows.ERROR_ACCESS_DENIED) ||
		errors.Is(err, windows.ERROR_SHARING_VIOLATION) ||
		errors.Is(err, windows.ERROR_LOCK_VIOLATION)
}

func renameWithRetry(source, destination string) error {
	var err error
	for attempt := 0; attempt < 8; attempt++ {
		if _, statErr := os.Stat(destination); statErr == nil {
			return os.ErrExist
		}
		err = os.Rename(source, destination)
		if err == nil || !isTransientWindowsFileError(err) {
			return err
		}
		time.Sleep(time.Duration(40*(attempt+1)) * time.Millisecond)
	}
	return err
}

func moveFileExWithRetry(sourcePath, destinationPath string) error {
	source, err := windows.UTF16PtrFromString(sourcePath)
	if err != nil {
		return err
	}
	destination, err := windows.UTF16PtrFromString(destinationPath)
	if err != nil {
		return err
	}
	for attempt := 0; attempt < 8; attempt++ {
		err = windows.MoveFileEx(source, destination, windows.MOVEFILE_REPLACE_EXISTING|windows.MOVEFILE_WRITE_THROUGH)
		if err == nil || !isTransientWindowsFileError(err) {
			return err
		}
		time.Sleep(time.Duration(40*(attempt+1)) * time.Millisecond)
	}
	return err
}
func writeCacheAnchor(path string, data []byte) error {
	if _, err := safePath(path); err != nil {
		return err
	}
	file, err := os.CreateTemp(filepath.Dir(path), filepath.Base(path)+".new-*")
	if err != nil {
		return err
	}
	defer os.Remove(file.Name())
	if _, err = file.Write(data); err == nil {
		err = file.Sync()
	}
	closeErr := file.Close()
	if err != nil {
		return err
	}
	if closeErr != nil {
		return closeErr
	}
	if err = protectTrustDirectory(file.Name()); err != nil {
		return err
	}
	return moveFileExWithRetry(file.Name(), path)
}
func protectTrustDirectory(path string) error {
	user, err := windows.GetCurrentProcessToken().GetTokenUser()
	if err != nil {
		return err
	}
	descriptor, err := windows.SecurityDescriptorFromString("D:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;FA;;;" + user.User.Sid.String() + ")")
	if err != nil {
		return err
	}
	dacl, _, err := descriptor.DACL()
	if err != nil {
		return err
	}
	return windows.SetNamedSecurityInfo(path, windows.SE_FILE_OBJECT, windows.DACL_SECURITY_INFORMATION|windows.PROTECTED_DACL_SECURITY_INFORMATION, nil, nil, dacl, nil)
}
func (s *trustStore) replay(header, bootstrap []byte) error {
	info, err := s.file.Stat()
	if err != nil {
		return err
	}
	if info.Size() > journalLimit {
		return errors.New("TUF trust journal exceeds its bound")
	}
	reader := bufio.NewReader(s.file)
	actual := make([]byte, len(header))
	if _, err = io.ReadFull(reader, actual); err != nil || !bytes.Equal(header, actual) {
		return errors.New("missing or corrupt TUF journal authority")
	}
	rootChain, err := trustedmetadata.New(bootstrap)
	if err != nil {
		return fmt.Errorf("invalid pinned journal root: %w", err)
	}
	s.size = int64(len(header))
	for {
		prefix := make([]byte, 8)
		n, readErr := io.ReadFull(reader, prefix)
		if readErr == io.EOF && n == 0 {
			break
		}
		if readErr == io.ErrUnexpectedEOF {
			return s.trimTail()
		}
		if readErr != nil {
			return readErr
		}
		length := binary.LittleEndian.Uint32(prefix)
		if length == 0 || length > recordLimit || binary.LittleEndian.Uint32(prefix[4:]) != ^length {
			return errors.New("corrupt TUF journal frame")
		}
		body := make([]byte, int(length)+36)
		if _, err = io.ReadFull(reader, body); err == io.EOF || err == io.ErrUnexpectedEOF {
			return s.trimTail()
		} else if err != nil {
			return err
		}
		sum := sha256.Sum256(body[:length])
		if !bytes.Equal(sum[:], body[length:length+32]) || binary.LittleEndian.Uint32(body[length+32:]) != journalCommit {
			return errors.New("corrupt committed TUF trust record")
		}
		var record trustRecord
		d := json.NewDecoder(bytes.NewReader(body[:length]))
		d.DisallowUnknownFields()
		if err = d.Decode(&record); err != nil {
			return err
		}
		if record.Sequence != s.sequence+1 || record.Previous != s.last || !validRole(record.Role) || len(record.Data) == 0 || len(record.Data) > 131072 {
			return errors.New("invalid TUF journal chain")
		}
		if s.sequence == 0 && (record.Role != "root" || !bytes.Equal(record.Data, bootstrap)) {
			return errors.New("TUF journal has no pinned bootstrap")
		}
		if record.Role == "root" && s.sequence != 0 {
			if _, err = rootChain.UpdateRoot(record.Data); err != nil {
				return fmt.Errorf("unauthorized cached root rotation: %w", err)
			}
		}
		if record.Role == "root" {
			s.roots = append(s.roots, append([]byte(nil), record.Data...))
		}
		s.latest[record.Role] = record.Data
		s.sequence = record.Sequence
		s.last = hex.EncodeToString(sum[:])
		s.size += 8 + int64(len(body))
	}
	if s.sequence == 0 {
		return errors.New("TUF journal initialization did not complete")
	}
	_, err = s.file.Seek(s.size, io.SeekStart)
	return err
}
func (s *trustStore) trimTail() error {
	if s.sequence == 0 {
		return errors.New("incomplete initial TUF trust record")
	}
	if err := s.file.Truncate(s.size); err != nil {
		return err
	}
	if err := s.file.Sync(); err != nil {
		return err
	}
	_, err := s.file.Seek(s.size, io.SeekStart)
	return err
}
func validRole(role string) bool {
	if role == "" || len(role) > 100 || strings.Contains(role, "..") {
		return false
	}
	for _, c := range role {
		if !(c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9' || c == '-' || c == '_') {
			return false
		}
	}
	return true
}
func (s *trustStore) append(role string, data []byte) (err error) {
	if s.fatal != nil {
		return s.fatal
	}
	defer func() {
		if err != nil {
			s.fatal = err
		}
	}()
	if bytes.Equal(s.latest[role], data) {
		return nil
	}
	if !validRole(role) || len(data) == 0 || len(data) > 131072 {
		return errors.New("unsupported TUF trust role")
	}
	encoded, err := json.Marshal(trustRecord{s.sequence + 1, role, data, s.last})
	if err != nil {
		return err
	}
	if len(encoded) > recordLimit {
		return errors.New("TUF trust journal is full")
	}
	if s.size+int64(len(encoded))+44 > journalLimit {
		if s.path != "" && len(s.header) > 0 && s.fault == nil && s.size >= journalCompactThreshold {
			if compactErr := s.compact(); compactErr != nil {
				return compactErr
			}
			encoded, err = json.Marshal(trustRecord{s.sequence + 1, role, data, s.last})
			if err != nil {
				return err
			}
		}
		if len(encoded) > recordLimit || s.size+int64(len(encoded))+44 > journalLimit {
			return errors.New("TUF trust journal is full")
		}
	}
	sum := sha256.Sum256(encoded)
	frame := make([]byte, len(encoded)+44)
	binary.LittleEndian.PutUint32(frame, uint32(len(encoded)))
	binary.LittleEndian.PutUint32(frame[4:], ^uint32(len(encoded)))
	copy(frame[8:], encoded)
	copy(frame[8+len(encoded):], sum[:])
	binary.LittleEndian.PutUint32(frame[len(frame)-4:], journalCommit)
	if s.fault != nil {
		if err = s.fault("before-write"); err != nil {
			return err
		}
	}
	if _, err = s.file.Write(frame); err != nil {
		return err
	}
	if s.fault != nil {
		if err = s.fault("before-sync"); err != nil {
			return err
		}
	}
	if err = s.file.Sync(); err != nil {
		return err
	}
	if s.fault != nil {
		if err = s.fault("after-sync"); err != nil {
			return err
		}
	}
	s.sequence++
	s.last = hex.EncodeToString(sum[:])
	s.size += int64(len(frame))
	copied := append([]byte(nil), data...)
	if role == "root" {
		s.roots = append(s.roots, copied)
	}
	s.latest[role] = copied
	if s.path != "" && len(s.header) > 0 && s.fault == nil && s.size >= journalCompactThreshold {
		if compactErr := s.compact(); compactErr != nil {
			return compactErr
		}
	}
	return nil
}

// compact rewrites the trust journal atomically with the verified root rotation chain and latest non-root roles.
func (s *trustStore) compact() error {
	if s.path == "" || len(s.header) == 0 || len(s.roots) == 0 {
		return nil
	}
	dir := filepath.Dir(s.path)
	var tmpPath string
	var handle windows.Handle
	for attempt := 0; attempt < 8; attempt++ {
		var suffix [12]byte
		if _, err := rand.Read(suffix[:]); err != nil {
			return err
		}
		candidate := filepath.Join(dir, "trust.journal.compact-"+hex.EncodeToString(suffix[:]))
		h, createErr := openJournalHandle(candidate, windows.CREATE_NEW)
		if createErr == nil {
			tmpPath = candidate
			handle = h
			break
		}
		if !errors.Is(createErr, windows.ERROR_FILE_EXISTS) && !os.IsExist(createErr) {
			return createErr
		}
	}
	if tmpPath == "" {
		return errors.New("could not allocate temporary trust journal compaction file")
	}
	defer os.Remove(tmpPath)

	compacted := &trustStore{file: os.NewFile(uintptr(handle), tmpPath), latest: map[string][]byte{}}
	writeErr := func() error {
		defer compacted.close()
		if _, err := compacted.file.Write(s.header); err != nil {
			return err
		}
		if err := compacted.file.Sync(); err != nil {
			return err
		}
		compacted.size = int64(len(s.header))
		for _, rootData := range s.roots {
			if err := compacted.append("root", rootData); err != nil {
				return err
			}
		}
		roles := make([]string, 0, len(s.latest))
		for role := range s.latest {
			if role != "root" {
				roles = append(roles, role)
			}
		}
		sort.Strings(roles)
		for _, role := range roles {
			if err := compacted.append(role, s.latest[role]); err != nil {
				return err
			}
		}
		return nil
	}()
	if writeErr != nil {
		return writeErr
	}
	if err := protectTrustDirectory(tmpPath); err != nil {
		return err
	}
	if err := s.close(); err != nil {
		return err
	}
	if err := moveFileExWithRetry(tmpPath, s.path); err != nil {
		// Reopen original journal if replacement failed so handle state stays consistent.
		if reopenHandle, reopenErr := openJournalHandleWithRetry(s.path, windows.OPEN_EXISTING); reopenErr == nil {
			s.file = os.NewFile(uintptr(reopenHandle), s.path)
			_, _ = s.file.Seek(s.size, io.SeekStart)
		}
		return err
	}
	newHandle, err := openJournalHandleWithRetry(s.path, windows.OPEN_EXISTING)
	if err != nil {
		return err
	}
	s.file = os.NewFile(uintptr(newHandle), s.path)
	s.sequence = compacted.sequence
	s.last = compacted.last
	s.size = compacted.size
	_, err = s.file.Seek(s.size, io.SeekStart)
	return err
}

// Load implements config.MetadataStore using the replay-verified trust journal.
func (s *trustStore) Load(ctx context.Context, role string) ([]byte, error) {
	if err := ctx.Err(); err != nil {
		return nil, err
	}
	if s.fatal != nil {
		return nil, &bridgeReasonError{"feed-trust-state", s.fatal}
	}
	if !validRole(role) {
		return nil, errors.New("unsupported TUF trust role")
	}
	data, ok := s.latest[role]
	if !ok {
		return nil, fs.ErrNotExist
	}
	return append([]byte(nil), data...), nil
}

// Persist implements config.MetadataStore by committing exact verified role bytes to the trust journal.
func (s *trustStore) Persist(ctx context.Context, role string, data []byte) error {
	if err := ctx.Err(); err != nil {
		return err
	}
	if !validRole(role) {
		return errors.New("unsupported TUF trust role")
	}
	if err := s.append(role, data); err != nil {
		return &bridgeReasonError{"feed-trust-state", err}
	}
	return nil
}
