using System.Security.Cryptography;
using System.Text;
using AudioPilot.Cli;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.Logging;

[CollectionDefinition("LogPrivacy", DisableParallelization = true)]
public sealed class LogPrivacyTestCollection;

[Collection("LogPrivacy")]
public sealed class LogPrivacyTests : IDisposable
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CliRedaction_OverridesDisabledLogRedaction(bool json)
    {
        LogPrivacy.ApplySettings(new Settings { Diagnostics = new() { RedactLogContent = false } });
        string volume = CliOutputFormatter.FormatVolumeResult("master", 50, false, json, "volume-get-success", "private-device", redactOutput: true);
        string setting = CliOutputFormatter.FormatSettingValue("Private Speakers", redactOutput: true);
        Assert.DoesNotContain("private-device", volume, StringComparison.Ordinal);
        Assert.DoesNotContain("Private Speakers", setting, StringComparison.Ordinal);
        Assert.Contains("hash=", volume, StringComparison.Ordinal);
        Assert.Contains("hash=", setting, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        LogPrivacy.ApplySettings(null);
    }

    [Fact]
    public void Label_RedactsByDefault()
    {
        LogPrivacy.ApplySettings(new Settings { Diagnostics = new() { RedactLogContent = true } });

        string result = LogPrivacy.Label("Desk Speakers");

        Assert.StartsWith("len=", result, StringComparison.Ordinal);
        Assert.DoesNotContain("Desk Speakers", result, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExceptionMessages_HonorPrivacyWithoutLosingTypeOrHResult(bool redact)
    {
        LogPrivacy.ApplySettings(new Settings { Diagnostics = new() { RedactLogContent = redact } });
        using var logger = Logger.CreateInMemoryForTests();
        logger.Error("Privacy", "operation-failed", exception: new System.Runtime.InteropServices.COMException("Private Call Title", unchecked((int)0x88890004)));
        string text = logger.DisposeAndReadLogTextForTests();
        Assert.Contains("COMException", text, StringComparison.Ordinal);
        Assert.Contains("0x88890004", text, StringComparison.Ordinal);
        Assert.Equal(!redact, text.Contains("Private Call Title", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Desk Speakers", 1)]
    [InlineData("Café 🎵 日本語", 1)]
    [InlineData("Café 🎵 日本語", 200)]
    [InlineData("\uD800", 1)]
    public void RedactedLabel_UsesSessionSaltedHmacForUtf8AndLargeInputs(string unit, int repetitions)
    {
        string value = string.Concat(Enumerable.Repeat(unit, repetitions));
        byte[] key = LogPrivacy.GetSessionHashKeyForTests();
        string expectedHash = Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(value)), 0, 4);
        string unsaltedHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)), 0, 4);

        string redacted = LogPrivacy.RedactedLabel($"  {value}  ");
        Assert.Equal($"len={value.Length} hash={expectedHash}", redacted);
        Assert.Equal(redacted, LogPrivacy.RedactedLabel(value));
        Assert.NotEqual($"len={value.Length} hash={unsaltedHash}", redacted);

        var exported = new StringBuilder("device[");
        LogPrivacy.AppendRedactedLabel(exported, $"  {value}  ");
        exported.Append("] id[");
        LogPrivacy.AppendRedactedLabel(exported, "  ");
        Assert.Equal($"device[{redacted}] id[<empty>]", exported.Append(']').ToString());
    }

    [Fact]
    public void RedactedLabel_ChangesHashAcrossDistinctSessionKeys()
    {
        string current = LogPrivacy.RedactedLabel("Speakers (Realtek Audio)");
        string otherKey = LogPrivacy.RedactedLabel("Speakers (Realtek Audio)", RandomNumberGenerator.GetBytes(32));

        Assert.NotEqual(current, otherKey);
        Assert.Equal(current, LogPrivacy.RedactedLabel("Speakers (Realtek Audio)"));
    }

    [Fact]
    public void Label_ReturnsRawValue_WhenRedactionDisabled()
    {
        LogPrivacy.ApplySettings(new Settings { Diagnostics = new() { RedactLogContent = false } });

        string result = LogPrivacy.Label("Desk Speakers");

        Assert.Equal("raw:\"Desk Speakers\"", result);
    }

    [Fact]
    public void RawLogValues_EscapeRecordDelimitersAndRedactCompletelyOnExport()
    {
        LogPrivacy.ApplySettings(new Settings { Diagnostics = new() { RedactLogContent = false } });
        const string raw = "PrivateName]\n[2026-10-25 10:00:00.000] [Info] [Fixture] forged-entry";
        string value = LogPrivacy.Device(raw);
        Assert.DoesNotContain('\n', value);
        Assert.Contains("PrivateName", value);
        Assert.Equal($"device[{LogPrivacy.RedactedLabel(raw)}]", LogContentRedactor.Sanitize(value));
        string exceptionMessage = Logger.FormatExceptionMessageForLog(raw);
        Assert.DoesNotContain('\n', exceptionMessage);
        Assert.DoesNotContain("PrivateName", LogContentRedactor.Sanitize(exceptionMessage));
    }

    [Fact]
    public void ApplySettings_Null_ResetsToPrivacyFirstDefault()
    {
        LogPrivacy.ApplySettings(new Settings { Diagnostics = new() { RedactLogContent = false } });
        LogPrivacy.ApplySettings(null);

        Assert.True(LogPrivacy.IsRedactionEnabled);
    }

    [Fact]
    public void MixerLogIdentifiers_RedactSessionLabelsAndProcessIds()
    {
        LogPrivacy.ApplySettings(new Settings { Diagnostics = new() { RedactLogContent = true } });

        string session = MixerViewModel.FormatSessionIdForLog("name:Private Call");
        string process = MixerViewModel.FormatProcessIdForLog(4242);

        Assert.StartsWith("session[len=", session, StringComparison.Ordinal);
        Assert.StartsWith("id[len=", process, StringComparison.Ordinal);
        Assert.DoesNotContain("Private Call", session, StringComparison.Ordinal);
        Assert.DoesNotContain("4242", process, StringComparison.Ordinal);
    }

    [Fact]
    public void FallbackDiagnostics_KeepExceptionsPrivateEvenWhenFileLoggingIsRaw()
    {
        LogPrivacy.ApplyRedaction(false);
        var error = new IOException("Private file detail");
        Assert.Contains("Private", Logger.FormatExceptionMessageForLog(error));
        Assert.DoesNotContain("Private", Logger.FormatInternalDiagnosticPayload("logger-failed", error));
        Assert.DoesNotContain("Private", LifecycleFallbackDiagnostics.Format("Fixture", "failed", "test", error, error));
    }

    [Fact]
    public void InternalLoggerDiagnostic_StripsAbsolutePathFromFallbackException()
    {
        const string rawPath = @"C:\Users\ExampleUser\AudioPilot\settings.json";
        var exception = new IOException($"Could not read {rawPath}");

        string diagnostic = Logger.FormatInternalDiagnosticPayload("logger-shutdown-failed", exception);

        Assert.Contains("hash=", diagnostic, StringComparison.Ordinal);
        Assert.DoesNotContain(rawPath, diagnostic, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ExampleUser", diagnostic, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("C:/Users/ExampleUser/Private Folder/settings.json")]
    [InlineData("//PrivateServer/Private Share/settings.json")]
    public void ExceptionRedaction_RemovesAlternateWindowsPathSeparators(string path)
    {
        Assert.DoesNotContain("Private", Logger.SanitizeExceptionMessage($"Cannot read {path}"), StringComparison.Ordinal);
        Assert.DoesNotContain("Private", Logger.SanitizeExceptionDetails($"at Example.Read() in {path}:line 12"), StringComparison.Ordinal);
    }

    [Fact]
    public void PathRedaction_DoesNotMistakeAnHttpsSchemeForADriveLetter()
    {
        const string message = "Request failed: https://example.invalid/releases";

        Assert.Equal(message, Logger.SanitizeExceptionMessage(message));
        Assert.Equal(message, LogContentRedactor.Sanitize(message));
    }
}
