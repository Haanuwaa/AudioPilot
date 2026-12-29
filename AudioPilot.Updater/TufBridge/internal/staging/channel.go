package staging

import (
	"errors"

	"github.com/theupdateframework/go-tuf/v2/metadata"
)

const channelField = "x-audiopilot-channel"

func requireChannel(root *metadata.Metadata[metadata.RootType], req Request) error {
	channel, ok := root.Signed.UnrecognizedFields[channelField].(string)
	if !ok || channel != req.Channel {
		return errors.New("authority root belongs to another update channel")
	}
	return nil
}

func validWindowsTrust(channel, trust string) bool {
	if channel == "stable" {
		return trust == "azure-artifact-signing"
	}
	return trust == "self-signed-staging" || trust == "publicly-trusted"
}

// A metadata-only renewal must preserve the immutable, already authenticated
// history. This exception must never authorize publication or installation.
func validCatalogTrust(channel, trust string) bool {
	return validWindowsTrust(channel, trust) || (channel == "stable" && trust == "self-signed")
}
