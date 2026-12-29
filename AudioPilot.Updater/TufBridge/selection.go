package main

import (
	"encoding/hex"
	"encoding/json"
	"errors"
	"io"
	"strconv"
	"strings"

	"github.com/theupdateframework/go-tuf/v2/metadata"
)

type releaseVersion [3]int64

func parseReleaseVersion(value string) (releaseVersion, error) {
	var result releaseVersion
	parts := strings.Split(value, ".")
	if len(parts) != 3 {
		return result, errors.New("version must have three numeric components")
	}
	for i, part := range parts {
		n, err := strconv.ParseInt(part, 10, 32)
		if err != nil || n < 0 || strconv.FormatInt(n, 10) != part {
			return result, errors.New("noncanonical version")
		}
		result[i] = n
	}
	return result, nil
}
func (v releaseVersion) compare(other releaseVersion) int {
	for i := range v {
		if v[i] < other[i] {
			return -1
		}
		if v[i] > other[i] {
			return 1
		}
	}
	return 0
}

func decodeTargetIdentity(target *metadata.TargetFiles) (targetIdentity, error) {
	if target == nil || target.Custom == nil {
		return targetIdentity{}, errors.New("missing signed target identity")
	}
	var identity targetIdentity
	d := json.NewDecoder(strings.NewReader(string(*target.Custom)))
	if err := d.Decode(&identity); err != nil {
		return targetIdentity{}, err
	}
	if d.Decode(new(any)) != io.EOF {
		return targetIdentity{}, errors.New("trailing target identity data")
	}
	return identity, nil
}

func targetResponse(name string, target *metadata.TargetFiles) (response, error) {
	if !validTarget(name) || target == nil || target.Custom == nil || target.Length <= 0 || target.Length > 1024*1024*1024 || len(target.Hashes["sha256"]) != 32 {
		return response{}, errors.New("invalid signed release package")
	}
	identity, err := decodeTargetIdentity(target)
	if err != nil {
		return response{}, err
	}
	return response{Target: name, Length: target.Length, SHA256: strings.ToUpper(hex.EncodeToString(target.Hashes["sha256"])), Custom: &identity}, nil
}

// Called only with the maintained client's authenticated top-level targets after Refresh succeeds.
func selectStable(req request, targets map[string]*metadata.TargetFiles) (response, error) {
	installed, err := parseReleaseVersion(req.InstalledVersion)
	if err != nil {
		return response{}, err
	}
	helper, err := parseReleaseVersion(req.HelperVersion)
	if err != nil {
		return response{}, err
	}
	if req.Channel != "stable" || !validVariant(req.Kind, req.Architecture, req.Runtime) {
		return response{}, errors.New("unsupported stable selection")
	}
	var latest releaseVersion
	found := false
	candidates := make([]response, 0, len(targets))
	for name, target := range targets {
		if strings.HasSuffix(name, ".delta.zip") {
			continue
		}
		if !validTarget(name) || target == nil || target.Custom == nil {
			continue // Ignore unrecognized future target formats/extensions or targets without custom metadata.
		}
		var route struct {
			Product      string `json:"product"`
			Channel      string `json:"channel"`
			Kind         string `json:"kind"`
			Architecture string `json:"architecture"`
			Runtime      string `json:"runtime"`
		}
		if json.Unmarshal(*target.Custom, &route) != nil || route.Product != "AudioPilot" || route.Channel != "stable" {
			continue
		}
		if route.Kind == "portable-delta" || (route.Kind != "msi" && route.Kind != "portable") {
			continue // Optional transports or future package kinds cannot set the release floor or abort selection.
		}
		if !validVariant(route.Kind, route.Architecture, route.Runtime) {
			continue // Ignore future architectures or runtime modes unknown to this client version.
		}
		candidate, e := targetResponse(name, target)
		if e != nil {
			return response{}, e
		}
		id := *candidate.Custom
		version, e := parseReleaseVersion(id.Version)
		if e != nil {
			return response{}, e
		}
		suffix := ".zip"
		if id.Kind == "msi" {
			suffix = ".msi"
		}
		if !strings.HasSuffix(name, suffix) {
			return response{}, errors.New("invalid stable variant")
		}
		if _, e = parseReleaseVersion(id.MinimumHelperVersion); e != nil {
			return response{}, e
		}
		if !found || version.compare(latest) > 0 {
			latest, found = version, true
		}
		candidates = append(candidates, candidate)
	}
	var selected *response
	for _, candidate := range candidates {
		id := candidate.Custom
		version, _ := parseReleaseVersion(id.Version)
		if version != latest || id.Kind != req.Kind || id.Architecture != req.Architecture || id.Runtime != req.Runtime {
			continue
		}
		if selected != nil {
			return response{}, errors.New("ambiguous stable package variant")
		}
		candidate.Status = "available"
		minimum, _ := parseReleaseVersion(id.MinimumHelperVersion)
		if minimum.compare(helper) > 0 {
			candidate.Status = "bootstrap-required"
		}
		selected = &candidate
	}
	if !found {
		return response{Status: "no-release"}, nil
	}
	version := strconv.FormatInt(latest[0], 10) + "." + strconv.FormatInt(latest[1], 10) + "." + strconv.FormatInt(latest[2], 10)
	if latest.compare(installed) <= 0 {
		return response{Status: "current", Version: version}, nil
	}
	if selected == nil {
		return response{Status: "variant-unavailable", Version: version}, nil
	}
	if req.Transport == "stable" && selected.Custom.WindowsTrust != "azure-artifact-signing" {
		return response{}, errors.New("unexpected stable publisher policy")
	}
	selected.Version = version
	if selected.Status == "available" {
		selected.Delta = portableDelta(req, *selected, targets)
	}
	return *selected, nil
}

type deltaTarget struct {
	Target string `json:"target"`
	Length int64  `json:"length"`
	SHA256 string `json:"sha256"`
}

func portableDelta(req request, full response, targets map[string]*metadata.TargetFiles) *deltaTarget {
	if full.Custom == nil || full.Custom.Kind != "portable" || !strings.HasSuffix(full.Target, ".zip") {
		return nil
	}
	installed, baseErr := parseReleaseVersion(req.InstalledVersion)
	version, versionErr := parseReleaseVersion(full.Custom.Version)
	helper, helperErr := parseReleaseVersion(req.HelperVersion)
	if baseErr != nil || versionErr != nil || helperErr != nil || version.compare(installed) <= 0 {
		return nil
	}
	name := strings.TrimSuffix(full.Target, ".zip") + ".from-" + req.InstalledVersion + ".delta.zip"
	delta, err := targetResponse(name, targets[name])
	if err != nil || delta.Length > full.Length-full.Length/4 {
		return nil
	}
	match := *full.Custom
	match.Kind = "portable-delta"
	match.MinimumHelperVersion = delta.Custom.MinimumHelperVersion
	minimum, err := parseReleaseVersion(match.MinimumHelperVersion)
	if *delta.Custom != match || err != nil || helper.compare(minimum) < 0 {
		return nil
	}
	return &deltaTarget{Target: delta.Target, Length: delta.Length, SHA256: delta.SHA256}
}

func validVariant(kind, architecture, runtime string) bool {
	return (kind == "portable" || kind == "msi") && (architecture == "win-x64" || architecture == "win-x86" || architecture == "win-arm64") &&
		(runtime == "self-contained" || kind == "portable" && runtime == "framework-dependent")
}
