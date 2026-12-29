package staging

import (
	"path/filepath"
	"testing"

	"github.com/theupdateframework/go-tuf/v2/metadata"
)

func TestAuthorityMustExplicitlyIdentifyItsChannel(t *testing.T) {
	if _, err := Execute(Request{Operation: "initialize", Repository: filepath.Join(t.TempDir(), "unspecified")}); err == nil {
		t.Fatal("initialized a repository without an explicit channel")
	}
	root := metadata.Root()
	for _, channel := range []string{"staging", "stable"} {
		req := Request{Channel: channel}
		for _, fields := range []map[string]any{nil, {channelField: nil}, {channelField: 1}, {channelField: ""}} {
			root.Signed.UnrecognizedFields = fields
			if requireChannel(root, req) == nil {
				t.Fatalf("accepted missing or malformed channel for %s", channel)
			}
		}
		root.Signed.UnrecognizedFields = map[string]any{channelField: channel}
		if err := requireChannel(root, req); err != nil {
			t.Fatal(err)
		}
	}
}

func TestStablePublisherTransitionKeepsHistoryAndRejectsDowngrade(t *testing.T) {
	repo := filepath.Join(t.TempDir(), "stable")
	created, err := Execute(Request{Operation: "initialize", Repository: repo, Channel: "stable"})
	if err != nil {
		t.Fatal(err)
	}
	keys := map[string]string{}
	for _, role := range []string{"targets", "snapshot", "timestamp"} {
		keys[role] = created.Keys[role]
	}
	stable := func(version, mode string) Package {
		pkg := candidate(t, version)
		pkg.Identity.Channel, pkg.Identity.WindowsTrust = "stable", mode
		return pkg
	}
	req := Request{Operation: "publish", Repository: repo, BootstrapHash: created.BootstrapHash, Channel: "stable", Keys: keys}
	legacy := stable("1.0.0", "self-signed")
	cloud := stable("1.0.1", "azure-artifact-signing")
	if validWindowsTrust("staging", cloud.Identity.WindowsTrust) {
		t.Fatal("production trust accepted in staging")
	}
	req.Packages = []Package{legacy, cloud}
	if _, err := Execute(req); err == nil {
		t.Fatal("mixed trust in a single publication")
	}
	req.Packages = []Package{legacy}
	if _, err := Execute(req); err == nil || !validCatalogTrust("stable", legacy.Identity.WindowsTrust) {
		t.Fatal("historical trust must be confined to existing catalog entries")
	}
	req.Packages = []Package{cloud}
	if _, err := Execute(req); err != nil {
		t.Fatal(err)
	}
	check := Request{Operation: "check", Repository: repo, BootstrapHash: created.BootstrapHash, Channel: "stable"}
	maintenance := check
	maintenance.Operation = "renew"
	maintenance.Keys = map[string]string{"snapshot": keys["snapshot"], "timestamp": keys["timestamp"]}
	if _, err := Execute(maintenance); err != nil {
		t.Fatal("online renewal failed", err)
	}
	if renewed, err := Execute(check); err != nil || renewed.Version != 2 || len(renewed.Artifacts) != 1 {
		t.Fatal("renewal did not preserve the approved release", err)
	}
	req.Packages = []Package{stable("1.0.2", "self-signed")}
	if _, err := Execute(req); err == nil {
		t.Fatal("downgrade accepted")
	}
	req.Packages[0].Identity.WindowsTrust = cloud.Identity.WindowsTrust
	req.Packages[0].Identity.WindowsPublisherSHA256 = "B" + cloud.Identity.WindowsPublisherSHA256[1:]
	if _, err := Execute(req); err == nil {
		t.Fatal("unapproved manifest signer change accepted")
	}
}

func TestStableAuthorityCannotAuthorizeStagingAndPreservesChannelAcrossRotation(t *testing.T) {
	repo := filepath.Join(t.TempDir(), "stable")
	created, err := Execute(Request{Operation: "initialize", Repository: repo, Channel: "stable"})
	if err != nil {
		t.Fatal(err)
	}
	keys := map[string]string{}
	for _, role := range []string{"targets", "snapshot", "timestamp"} {
		keys[role] = created.Keys[role]
	}
	pkg := candidate(t, "1.0.1")
	pkg.Identity.Channel, pkg.Identity.WindowsTrust = "stable", "azure-artifact-signing"
	req := Request{Operation: "publish", Repository: repo, BootstrapHash: created.BootstrapHash, Channel: "stable", Keys: keys, Packages: []Package{pkg}}
	if _, err = Execute(req); err != nil {
		t.Fatal(err)
	}
	check := Request{Operation: "check", Repository: repo, BootstrapHash: created.BootstrapHash, Channel: "stable"}
	if verified, err := Execute(check); err != nil || verified.Channel != "stable" {
		t.Fatal("stable verification", verified, err)
	}
	check.Channel = "staging"
	if _, err = Execute(check); err == nil {
		t.Fatal("stable root accepted as staging")
	}
	req.Packages[0].Identity.Channel = "staging"
	if _, err = Execute(req); err == nil {
		t.Fatal("staging target accepted by stable authority")
	}
	rotated, err := Execute(Request{Operation: "rotate", Repository: repo, BootstrapHash: created.BootstrapHash, Channel: "stable", Destination: filepath.Join(t.TempDir(), "rotated"), RootSigners: []string{created.Keys["root"]}})
	if err != nil || rotated.Channel != "stable" || rotated.RootVersion != 2 {
		t.Fatal("stable rotation", rotated, err)
	}
}
