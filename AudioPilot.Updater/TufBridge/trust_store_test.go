package main

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"io/fs"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"testing"
)

func openTestStore(t *testing.T, req request) *trustStore {
	t.Helper()
	bootstrap, err := os.ReadFile(filepath.Join(req.Repository, "bootstrap.root.json"))
	if err != nil {
		t.Fatal(err)
	}
	store, err := openTrustStore(req.Cache, req.BootstrapHash, bootstrap)
	if err != nil {
		t.Fatal(err)
	}
	return store
}
func TestTornTailRetainsCommittedTimestampFloor(t *testing.T) {
	f, req := setupRepository(t)
	f.timestamp.Signed.Version = 2
	writeFixture(t, f, req.Repository)
	requireVerified(t, req)
	path := filepath.Join(req.Cache, "trust.journal")
	before, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}
	file, err := os.OpenFile(path, os.O_APPEND|os.O_WRONLY, 0600)
	if err != nil {
		t.Fatal(err)
	}
	if _, err = file.Write([]byte{20, 0, 0}); err != nil {
		t.Fatal(err)
	}
	file.Close()
	store := openTestStore(t, req)
	store.close()
	after, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(before, after) {
		t.Fatal("incomplete tail did not recover exactly")
	}
	f.timestamp.Signed.Version = 1
	writeFixture(t, f, req.Repository)
	requireRejected(t, req)
}
func TestCommittedCorruptionCannotFallBack(t *testing.T) {
	_, req := setupRepository(t)
	requireVerified(t, req)
	path := filepath.Join(req.Cache, "trust.journal")
	data, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}
	data[len(data)-10] ^= 1
	if err = os.WriteFile(path, data, 0600); err != nil {
		t.Fatal(err)
	}
	requireRejected(t, req)
}

func TestCachedRootMustBeAuthorizedByTheBootstrap(t *testing.T) {
	_, req := setupRepository(t)
	unrelated, other := setupRepository(t)
	unrelated.root.Signed.Version = 2
	writeFixture(t, unrelated, other.Repository)
	untrusted, err := os.ReadFile(filepath.Join(other.Repository, "metadata", "2.root.json"))
	if err != nil {
		t.Fatal(err)
	}
	bootstrap, err := os.ReadFile(filepath.Join(req.Repository, "bootstrap.root.json"))
	if err != nil {
		t.Fatal(err)
	}
	store := openTestStore(t, req)
	if err = store.append("root", untrusted); err != nil {
		store.close()
		t.Fatal(err)
	}
	if err = store.close(); err != nil {
		t.Fatal(err)
	}

	reopened, err := openTrustStore(req.Cache, req.BootstrapHash, bootstrap)
	if reopened != nil {
		reopened.close()
	}
	if err == nil || !strings.Contains(err.Error(), "unauthorized cached root rotation") {
		t.Fatalf("unrelated cached root was not rejected by chain replay: %v", err)
	}
}

func TestLosingCacheDirectoryOrAnchorCannotResetTrust(t *testing.T) {
	for _, missing := range []string{"directory", "anchor"} {
		t.Run(missing, func(t *testing.T) {
			_, req := setupRepository(t)
			requireVerified(t, req)
			var err error
			if missing == "directory" {
				err = os.RemoveAll(req.Cache)
			} else {
				err = os.Remove(req.Cache + ".anchor")
			}
			if err != nil {
				t.Fatal(err)
			}
			requireRejected(t, req)
		})
	}
}
func TestVerifiedTimestampSurvivesLaterRefreshFailure(t *testing.T) {
	f, req := setupRepository(t)
	requireVerified(t, req)
	f.timestamp.Signed.Version = 2
	f.snapshot.Signed.Version = 2
	writeFixture(t, f, req.Repository)
	if err := os.Remove(filepath.Join(req.Repository, "metadata", "2.snapshot.json")); err != nil {
		t.Fatal(err)
	}
	requireRejected(t, req)
	f.timestamp.Signed.Version = 1
	f.snapshot.Signed.Version = 1
	writeFixture(t, f, req.Repository)
	requireRejected(t, req)
}
func TestJournalFaultsNeverAuthorizeAndRecoverCompleteAdvances(t *testing.T) {
	for _, boundary := range []string{"before-write", "before-sync", "after-sync"} {
		t.Run(boundary, func(t *testing.T) {
			_, req := setupRepository(t)
			store := openTestStore(t, req)
			store.fault = func(stage string) error {
				if stage == boundary {
					return errors.New("injected disk failure")
				}
				return nil
			}
			data, err := os.ReadFile(filepath.Join(req.Repository, "metadata", "1.targets.json"))
			if err != nil {
				t.Fatal(err)
			}
			if err := store.append("targets", data); err == nil {
				t.Fatal("failed persistence returned success")
			}
			if err := store.append("targets", data); err == nil {
				t.Fatal("failed writer was reused")
			}
			store.close()
			recovered := openTestStore(t, req)
			defer recovered.close()
			if boundary != "before-write" && !bytes.Equal(recovered.latest["targets"], data) {
				t.Fatal("complete advance was forgotten")
			}
		})
	}
}

func TestProcessExitAfterFlushRetainsTimestampFloor(t *testing.T) {
	f, req := setupRepository(t)
	requireVerified(t, req)
	f.timestamp.Signed.Version = 2
	writeFixture(t, f, req.Repository)
	encoded, err := json.Marshal(req)
	if err != nil {
		t.Fatal(err)
	}
	command := exec.Command(os.Args[0], "-test.run=^TestJournalExitChild$")
	command.Env = append(os.Environ(), "AUDIOPILOT_JOURNAL_TEST="+string(encoded))
	err = command.Run()
	var exited *exec.ExitError
	if !errors.As(err, &exited) || exited.ExitCode() != 83 {
		t.Fatalf("child did not stop at the committed boundary: %v", err)
	}
	f.timestamp.Signed.Version = 1
	writeFixture(t, f, req.Repository)
	requireRejected(t, req)
}
func TestJournalExitChild(t *testing.T) {
	input := os.Getenv("AUDIOPILOT_JOURNAL_TEST")
	if input == "" {
		t.Skip("subprocess fixture")
	}
	var req request
	if err := json.Unmarshal([]byte(input), &req); err != nil {
		t.Fatal(err)
	}
	store := openTestStore(t, req)
	store.fault = func(stage string) error {
		if stage == "after-sync" {
			os.Exit(83)
		}
		return nil
	}
	data, err := os.ReadFile(filepath.Join(req.Repository, "metadata", "timestamp.json"))
	if err != nil {
		t.Fatal(err)
	}
	if err = store.append("timestamp", data); err != nil {
		t.Fatal(err)
	}
	t.Fatal("injected process exit was not reached")
}
func TestJournalExcludesConcurrentWriters(t *testing.T) {
	_, req := setupRepository(t)
	store := openTestStore(t, req)
	defer store.close()
	bootstrap, _ := os.ReadFile(filepath.Join(req.Repository, "bootstrap.root.json"))
	if other, err := openTrustStore(req.Cache, req.BootstrapHash, bootstrap); err == nil {
		other.close()
		t.Fatal("concurrent journal writer was admitted")
	}
}

func TestTrustStoreMetadataStoreContractAndZeroTempWorkingDirs(t *testing.T) {
	_, req := setupRepository(t)
	requireVerified(t, req)

	entries, err := os.ReadDir(req.Cache)
	if err != nil {
		t.Fatal(err)
	}
	for _, entry := range entries {
		if strings.HasPrefix(entry.Name(), "work-") {
			t.Fatalf("unexpected temporary working cache directory created: %s", entry.Name())
		}
	}

	store := openTestStore(t, req)
	defer store.close()

	if _, err = store.Load(context.Background(), "nonexistent-role"); !errors.Is(err, fs.ErrNotExist) {
		t.Fatalf("expected fs.ErrNotExist for missing role, got %v", err)
	}
	cancelled, cancel := context.WithCancel(context.Background())
	cancel()
	if _, err = store.Load(cancelled, "root"); !errors.Is(err, context.Canceled) {
		t.Fatalf("expected context.Canceled on cancelled Load, got %v", err)
	}
	if err = store.Persist(cancelled, "targets", []byte("{}")); !errors.Is(err, context.Canceled) {
		t.Fatalf("expected context.Canceled on cancelled Persist, got %v", err)
	}

	store.fault = func(string) error { return errors.New("disk full") }
	err = store.Persist(context.Background(), "targets", []byte("{\"updated\":true}"))
	if failureReason(err) != "feed-trust-state" {
		t.Fatalf("expected feed-trust-state reason on Persist failure, got %q (%v)", failureReason(err), err)
	}
}

func TestTrustJournalCompactionPreservesLatestFloorsAndShrinksFile(t *testing.T) {
	previousThreshold := journalCompactThreshold
	journalCompactThreshold = 2048
	t.Cleanup(func() { journalCompactThreshold = previousThreshold })

	f, req := setupRepository(t)
	requireVerified(t, req)
	for version := int64(2); version <= 8; version++ {
		f.timestamp.Signed.Version = version
		f.snapshot.Signed.Version = version
		writeFixture(t, f, req.Repository)
		requireVerified(t, req)
	}
	info, err := os.Stat(filepath.Join(req.Cache, "trust.journal"))
	if err != nil {
		t.Fatal(err)
	}
	if info.Size() >= 8192 {
		t.Fatalf("expected compacted trust journal to stay small, got %d bytes", info.Size())
	}
	// Rollback floor must still be enforced after compaction.
	f.timestamp.Signed.Version = 7
	f.snapshot.Signed.Version = 7
	writeFixture(t, f, req.Repository)
	requireRejected(t, req)
}

func TestTrustJournalCompactionPreservesMultiRootRotationChain(t *testing.T) {
	previousThreshold := journalCompactThreshold
	journalCompactThreshold = 2048
	t.Cleanup(func() { journalCompactThreshold = previousThreshold })

	f, req := setupRepository(t)
	requireVerified(t, req)
	f.root.Signed.Version = 2
	f.timestamp.Signed.Version = 2
	f.snapshot.Signed.Version = 2
	writeFixture(t, f, req.Repository)
	requireVerified(t, req)
	for version := int64(3); version <= 6; version++ {
		f.timestamp.Signed.Version = version
		f.snapshot.Signed.Version = version
		writeFixture(t, f, req.Repository)
		requireVerified(t, req)
	}
	store := openTestStore(t, req)
	defer store.close()
	if len(store.roots) != 2 {
		t.Fatalf("expected compacted trust journal to retain both rotated roots, got %d", len(store.roots))
	}
}
