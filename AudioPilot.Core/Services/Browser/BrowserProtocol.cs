using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AudioPilot.Services.Browser;

// Optional snapshot of the player's controls. Tab mute is independent of the player.
[Flags]
public enum BrowserControls { None = 0, Playback = 1, Seek = 2, Previous = 4, Next = 8 }

public sealed record BrowserTab(string Id, string Site, string Title, bool Playing, bool Audible,
    bool Muted, double Position, double Duration, bool CanSeek, double Volume)
{
    [JsonIgnore] public string Browser { get; init; } = "";
    public BrowserControls? Controls { get; init; }

    // The extension reserves -1 for pages without a directly selectable media
    // element, including site buttons and temporarily remembered pause targets.
    [JsonIgnore] internal bool HasDirectPlayer => Volume >= 0;
}

internal sealed record BrowserMessage(string Type, BrowserTab[]? Tabs = null, string? Pin = null,
    string? Browser = null, string? Request = null, bool? Ok = null, string? Expected = null);

internal static class BrowserProtocol
{
    internal const int DocumentLimit = 32;
    private static readonly JsonSerializerOptions Json = new()
    {
        AllowDuplicateProperties = false,
        MaxDepth = 4,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    // Only canonical ASCII hostnames. A site is never a URL, a suffix match or a wildcard.
    internal static bool IsValidSite(string? site)
    {
        if (site is not { Length: > 0 and <= 253 }) return false;
        int label = 0;
        char previous = '.';
        foreach (char c in site)
        {
            if (c == '.')
            {
                if (label == 0 || previous == '-') return false;
                label = 0;
            }
            else if (++label > 63 || (c is not (>= 'a' and <= 'z' or >= '0' and <= '9') &&
                 (c != '-' || label == 1))) return false;
            previous = c;
        }
        return label != 0 && previous != '-';
    }

    internal static BrowserMessage Decode(ReadOnlySpan<byte> payload)
    {
        BrowserMessage? message = JsonSerializer.Deserialize<BrowserMessage>(payload, Json);
        if (message is { Request.Length: > 0 and <= 64, Tabs: null, Pin: null, Browser: null, Expected: null }
            and ({ Type: "result", Ok: not null } or { Type: "unconfirmed", Ok: null }))
            return message;
        if (message is not { Type: "state", Tabs: { Length: <= DocumentLimit } tabs, Request: null, Ok: null }
            || message.Browser is { Length: > 64 }) throw new InvalidDataException();
        if (message.Pin == "" ? !ValidId(message.Expected) : message.Expected != null) throw new InvalidDataException();

        bool validPin = string.IsNullOrEmpty(message.Pin);
        for (int i = 0; i < tabs.Length; i++)
        {
            BrowserTab tab = tabs[i];
            if (tab is null || !IsValidSite(tab.Site) || !ValidId(tab.Id)
                || tab.Title is not { Length: <= 256 } || tab.Title.Any(char.IsControl)
                || tab.Position is < 0 or > 31536000 || tab.Duration is < 0 or > 31536000
                || tab.Volume is not (-1 or >= 0 and <= 1)) throw new InvalidDataException();
            if (tab.Controls is { } controls && !ValidControls(tab, controls)) throw new InvalidDataException();
            for (int j = 0; j < i; j++)
                if (tab.Id == tabs[j].Id) throw new InvalidDataException();
            if (tab.Id == message.Pin) validPin = true;
        }
        return validPin ? message : throw new InvalidDataException();
    }

    private static bool ValidId(string? id) => id is { Length: > 0 and <= 64 }
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static bool ValidControls(BrowserTab tab, BrowserControls controls)
    {
        if (controls == BrowserControls.None) return !tab.Playing && !tab.CanSeek && !tab.HasDirectPlayer;
        const BrowserControls known = BrowserControls.Playback | BrowserControls.Seek | BrowserControls.Previous | BrowserControls.Next;
        if ((controls & ~known) != 0 || !controls.HasFlag(BrowserControls.Playback)
            || controls.HasFlag(BrowserControls.Seek) != tab.CanSeek) return false;
        if (tab.HasDirectPlayer) return true;
        // A site's transport buttons can control a queue without exposing a
        // media element. Only advertise skips for an active, untimed player.
        return !tab.CanSeek && (controls == BrowserControls.Playback ||
            (tab.Playing && tab.Position == 0 && tab.Duration == 0));
    }

    internal static bool Allowed(string action, double value) => action switch
    {
        "seek" => value is >= -86400 and <= 86400,
        "play" or "pause" or "toggle" or "next" or "previous" or "mute" or "unmute" or "status" => value == 0,
        _ => false,
    };

    internal static byte[] Encode(string request, string id, string action, double value, long expiresAt) =>
        Frame(JsonSerializer.SerializeToUtf8Bytes(new { type = "command", request, id, action, value, expiresAt }));

    internal static byte[] Selection(string id) => Frame(JsonSerializer.SerializeToUtf8Bytes(new { type = "pin", id }));

    internal static byte[] Capabilities() => Frame("""{"type":"capabilities","version":1,"indirectTracks":true,"unconfirmed":true}"""u8.ToArray());

    private static byte[] Frame(byte[] json)
    {
        byte[] frame = new byte[json.Length + 4];
        BinaryPrimitives.WriteInt32LittleEndian(frame, json.Length);
        json.CopyTo(frame, 4);
        return frame;
    }
}
