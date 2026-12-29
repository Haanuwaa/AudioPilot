"use strict";

const { test } = require("node:test");
const assert = require("node:assert/strict");
const { createHash } = require("node:crypto");
const { source } = require("./fixtures");

test("all popup messages are translated for every supported locale", () => {
    const messages = JSON.parse(source("messages.json"));
    assert.deepEqual(Object.keys(messages).sort(), [
        "ar", "de", "en", "es", "fr", "hi", "id", "it", "ja", "ko", "pl", "pt_BR", "ru", "th", "tr", "uk", "zh_CN", "zh_TW"
    ]);
    for (const [locale, language] of Object.entries(messages)) {
        assert.deepEqual(Object.keys(language).sort(), Object.keys(messages.en).sort(), locale);
        for (const [key, value] of Object.entries(language)) assert.ok(value.trim(), locale + "." + key);
    }
});

test("the extension requests site access only on demand and excludes private browsing", () => {
    const manifest = JSON.parse(source("manifest.json"));
    assert.deepEqual(manifest.permissions, ["activeTab", "scripting", "nativeMessaging", "alarms", "storage"]);
    assert.deepEqual(manifest.optional_host_permissions, ["https://*/*", "http://*/*"]);
    assert.equal(manifest.host_permissions, undefined);
    assert.equal(manifest.incognito, "not_allowed");
});

test("extension identities match the installed and development host allowlists", () => {
    const manifest = JSON.parse(source("manifest.json"));
    const id = createHash("sha256").update(Buffer.from(manifest.key, "base64")).digest("hex")
        .slice(0, 32).replace(/./g, c => "abcdefghijklmnop"[parseInt(c, 16)]);
    const transport = source("../../AudioPilot.Core/Services/Browser/BrowserTransport.cs");
    for (const browser of ["chromium", "gecko"]) {
        const native = JSON.parse(source("../../AudioPilot.BrowserHost/audiopilot." + browser + ".json"));
        assert.equal(native.name, "com.audiopilot.browser");
        assert.equal(native.path, "AudioPilot.BrowserHost.exe");
        assert.equal(native.type, "stdio");
        if (browser === "chromium") assert.deepEqual(native.allowed_origins, ["chrome-extension://" + id + "/"]);
        else assert.deepEqual(native.allowed_extensions, ["audiopilot@haanuwaa.github.io"]);
    }
    const registration = source("../../scripts/register-BrowserHost.ps1");
    assert.ok(transport.includes('ChromeId = "' + id + '"'));
    const geckoId = "audiopilot@haanuwaa.github.io";
    assert.ok(transport.includes('GeckoId = "' + geckoId + '"'));
    assert.ok(source("build.ps1").includes("$firefoxId = '" + geckoId + "'"));
    // Standalone registration must accept exactly the same identities as the MSI.
    assert.deepEqual(registration.split(/\r?\n/).map(line => line.trim())
        .filter(line => line.startsWith("$data.allowed_")), [
        "$data.allowed_extensions = @('" + geckoId + "')",
        "$data.allowed_origins = @('chrome-extension://" + id + "/')"
    ]);
});
