"use strict";

document.documentElement.classList.add("js");

const releaseVersion = document.getElementById("verify-snippet")?.dataset.version;
const verifyPackage = document.getElementById("verify-package");

function packageFile(kind, arch) {
  const suffix = {
    installer: `${arch}.msi`,
    framework: `FrameworkDependent-win-${arch}.zip`,
    portable: `SelfContained-win-${arch}.zip`,
  }[kind];
  return `AudioPilot-${releaseVersion}-${suffix}`;
}

function parseReleaseDownloads() {
  const dataElement = document.getElementById("release-data");
  if (!dataElement || !dataElement.textContent) return null;
  try {
    const parsed = JSON.parse(dataElement.textContent);
    return parsed && typeof parsed === "object" ? parsed : null;
  } catch {
    return null;
  }
}

function hasCompletePackages(entry, arch) {
  if (
    !entry ||
    !/^\d+\.\d+\.\d+$/.test(releaseVersion) ||
    !["x64", "arm64", "x86"].includes(arch)
  ) return false;
  const prefix = `https://github.com/Haanuwaa/AudioPilot/releases/download/v${releaseVersion}/`;
  return ["installer", "framework", "portable"].every((kind) => {
    const pkg = entry[kind];
    return (
      pkg &&
      pkg.url === prefix + packageFile(kind, arch) &&
      typeof pkg.sha256 === "string" &&
      /^[a-f0-9]{64}$/.test(pkg.sha256) &&
      typeof pkg.size === "string" &&
      pkg.size.length > 0
    );
  });
}

const downloads = parseReleaseDownloads();
const architecture = document.getElementById("architecture");
const archButtons = [...document.querySelectorAll("[data-arch]")];
const archHint = document.getElementById("arch-hint");
const archStatus = document.getElementById("arch-status");

const archDescriptions = {
  x64: "Most Windows PCs",
  arm64: "Windows on ARM",
  x86: "32-bit Windows",
};

for (const control of document.querySelectorAll("[data-enhanced]")) {
  control.hidden = false;
}

// Leave the static x64 download and verification pair intact on incomplete data.
const validArches = archButtons
  .map((button) => button.dataset.arch)
  .filter((arch) => hasCompletePackages(downloads?.[arch], arch));

if (validArches.includes("x64")) {
  for (const control of document.querySelectorAll("[data-arch-enhanced]")) {
    control.hidden = false;
  }
  for (const button of archButtons) {
    button.hidden = !validArches.includes(button.dataset.arch);
  }
}

function updateVerification() {
  const snippet = document.getElementById("verify-snippet");
  const arch = architecture?.value;
  if (!snippet || !validArches.includes(arch) || !verifyPackage) return;
  const kind = verifyPackage.value;
  if (!["installer", "framework", "portable"].includes(kind)) return;
  const file = packageFile(kind, arch);
  const hash = downloads[arch][kind].sha256;
  snippet.textContent = `(Get-FileHash -LiteralPath '.\\${file}' -Algorithm SHA256 -ErrorAction Stop).Hash -eq '${hash}'`;
  resetVerifyCopy();
}

verifyPackage?.addEventListener("change", updateVerification);

function setDownloadCtaLabel(link, text) {
  // Keep the existing decorative arrow and its accessible markup.
  link.firstChild.textContent = `${text} `;
}

function updateDownloads(selectedArch, announce = false) {
  if (!architecture || !validArches.includes("x64")) return;
  const requested = selectedArch ?? architecture.value;
  const arch = validArches.includes(requested) ? requested : "x64";
  const selected = downloads[arch];

  const label = arch === "arm64" ? "ARM64" : arch;
  const links = [];
  for (const kind of ["installer", "framework", "portable"]) {
    const link = document.getElementById(`${kind}-download`);
    const size = document.getElementById(`${kind}-size`);
    if (!link || !size) return;
    links.push([kind, link, size]);
  }

  architecture.value = arch;
  for (const button of archButtons) {
    button.setAttribute("aria-pressed", String(button.dataset.arch === arch));
  }

  const ctaLabels = {
    installer: `Download ${label} installer`,
    framework: `Download ${label} framework-dependent ZIP`,
    portable: `Download ${label} self-contained ZIP`,
  };

  for (const [kind, link, size] of links) {
    link.href = selected[kind].url;
    size.textContent = `${label} · ${selected[kind].size} · ${kind === "installer" ? "MSI" : "ZIP"}`;
    setDownloadCtaLabel(link, ctaLabels[kind]);
  }

  if (archHint && archDescriptions[arch]) {
    archHint.textContent = archDescriptions[arch];
  }

  updateVerification();

  if (announce && archStatus) {
    archStatus.textContent = `Updated download links for ${label} (${archDescriptions[arch] ?? label}).`;
  }
}

for (const button of archButtons) {
  button.addEventListener("click", () => {
    if (button.getAttribute("aria-pressed") === "true") return;
    updateDownloads(button.dataset.arch, true);
  });
}

if (architecture) {
  architecture.addEventListener("change", () => updateDownloads(undefined, true));
}
window.addEventListener("pageshow", () => updateDownloads(undefined, false));

const heroThemeButtons = [...document.querySelectorAll("[data-theme]")];

function setHeroPreviewTheme(theme) {
  const normalized = theme === "light" ? "light" : "dark";
  for (const button of heroThemeButtons) {
    button.setAttribute(
      "aria-pressed",
      String(button.dataset.theme === normalized),
    );
  }
  const image = document.getElementById("hero-screenshot");
  if (!image) return;
  const tab = normalized === "light" ? "Input" : "Output";
  const themeName = normalized === "light" ? "Light" : "Dark";
  image.src = `assets/main_window_${normalized}.png`;
  image.alt = `AudioPilot ${tab} tab in ${themeName} theme with a device switch order and configurable shortcut`;
  const shell = image.closest(".window-shell");
  if (shell) {
    shell.dataset.previewTheme = normalized;
  }
  const windowTitle = document.getElementById("hero-window-title");
  if (windowTitle) {
    windowTitle.textContent = `AudioPilot · ${tab}`;
  }
  const fullsize = document.getElementById("hero-fullsize");
  if (fullsize) {
    fullsize.href = `assets/main_window_${normalized}.png`;
    fullsize.dataset.lightboxTitle = `AudioPilot · ${tab} (${themeName})`;
    fullsize.setAttribute(
      "aria-label",
      `View full-size ${tab} screenshot (opens preview)`,
    );
  }
  const shortcutLetter = document.getElementById("hero-shortcut-letter");
  const shortcutKeys = document.getElementById("hero-shortcut-keys");
  const shortcutCaption = document.getElementById("hero-shortcut-caption");
  if (shortcutLetter) {
    shortcutLetter.textContent = normalized === "light" ? "I" : "O";
  }
  if (shortcutKeys) {
    shortcutKeys.setAttribute(
      "aria-label",
      normalized === "light"
        ? "Example shortcut Ctrl Alt I"
        : "Example shortcut Ctrl Alt O",
    );
  }
  if (shortcutCaption) {
    shortcutCaption.textContent =
      normalized === "light"
        ? "Cycle your saved input devices from any app. Choose a keyboard shortcut, mouse button, gamepad chord, or MIDI trigger."
        : "Cycle your saved output devices from any app. Choose a keyboard shortcut, mouse button, gamepad chord, or MIDI trigger.";
  }
}

for (const button of heroThemeButtons) {
  button.addEventListener("click", () => {
    if (button.getAttribute("aria-pressed") === "true") return;
    setHeroPreviewTheme(button.dataset.theme);
  });
}

const siteThemeToggle = document.getElementById("site-theme-toggle");
const lightPreference = window.matchMedia("(prefers-color-scheme: light)");

function getCurrentSiteTheme() {
  const explicit = document.documentElement.dataset.siteTheme;
  if (explicit === "light" || explicit === "dark") return explicit;
  return lightPreference.matches ? "light" : "dark";
}

function syncThemeChrome(theme) {
  const isLight = theme === "light";
  if (siteThemeToggle) {
    const actionLabel = isLight
      ? "Switch to dark theme"
      : "Switch to light theme";
    siteThemeToggle.setAttribute("aria-label", actionLabel);
    siteThemeToggle.title = actionLabel;
  }
  const themeColor = document.querySelector('meta[name="theme-color"]');
  if (themeColor) {
    themeColor.setAttribute("content", isLight ? "#f6f7f9" : "#121315");
  }
}

function applySiteTheme(theme, syncHero = false) {
  document.documentElement.dataset.siteTheme = theme;
  syncThemeChrome(theme);
  if (syncHero) {
    setHeroPreviewTheme(theme);
  }
}

syncThemeChrome(getCurrentSiteTheme());

if (siteThemeToggle) {
  siteThemeToggle.addEventListener("click", () => {
    const next = getCurrentSiteTheme() === "light" ? "dark" : "light";
    applySiteTheme(next, true);
  });
}

if (typeof lightPreference.addEventListener === "function") {
  lightPreference.addEventListener("change", (event) => {
    if (document.documentElement.dataset.siteTheme) return;
    syncThemeChrome(event.matches ? "light" : "dark");
  });
}

const views = {
  mixer: {
    label: "Volume Mixer",
    image: "volume_mixer.png",
    width: 968,
    height: 880,
    alt: "AudioPilot Volume Mixer showing active devices, application levels and mute controls",
  },
  routines: {
    label: "Routines",
    image: "routines_dashboard.png",
    width: 968,
    height: 1180,
    alt: "AudioPilot Routines tab with saved routines, triggers, conditions, and details pane",
  },
  input: {
    label: "Recording Mixer",
    image: "recording_mixer.png",
    width: 968,
    height: 880,
    alt: "AudioPilot Recording Mixer showing the active microphone, recording apps, and mute controls",
  },
  picker: {
    label: "Quick Device Picker",
    image: "device_picker.png",
    width: 920,
    height: 960,
    alt: "AudioPilot Quick Device Picker flyout for searching and switching output or input devices",
  },
  diagnostics: {
    label: "Diagnostics",
    image: "diagnostics.png",
    width: 1328,
    height: 1122,
    alt: "AudioPilot Diagnostics window showing runtime health, recent operations, and support bundle export",
  },
  settings: {
    label: "Settings",
    image: "settings.png",
    width: 968,
    height: 1112,
    alt: "AudioPilot Settings showing search, language, theme, app behavior, and window and tray controls",
  },
};

const viewTabs = [...document.querySelectorAll("[data-view]")];
const viewPanels = document.querySelectorAll("[data-view-panel], [data-view-caption]");

function activateViewTab(button, moveFocus = false) {
  const view = views[button.dataset.view];
  if (!view) return;
  for (const sibling of viewTabs) {
    const selected = sibling === button;
    sibling.setAttribute("aria-selected", String(selected));
    sibling.tabIndex = selected ? 0 : -1;
  }
  for (const panel of viewPanels) {
    const active =
      (panel.dataset.viewPanel ?? panel.dataset.viewCaption) ===
      button.dataset.view;
    panel.classList.toggle("is-active", active);
    panel.setAttribute("aria-hidden", String(!active));
    panel.toggleAttribute("inert", !active);
    if (panel.hasAttribute("data-view-panel")) {
      panel.tabIndex = active ? 0 : -1;
    }
  }
  const image = document.getElementById("detail-screenshot");
  if (image) {
    image.src = `assets/${view.image}`;
    image.alt = view.alt;
    image.width = view.width;
    image.height = view.height;
  }
  const detailTitle = document.getElementById("detail-window-title");
  if (detailTitle) {
    detailTitle.textContent = `AudioPilot · ${view.label}`;
  }
  const fullsize = document.getElementById("detail-fullsize");
  if (fullsize) {
    fullsize.href = `assets/${view.image}`;
    fullsize.dataset.lightboxTitle = `AudioPilot · ${view.label}`;
    fullsize.setAttribute(
      "aria-label",
      `View full-size ${view.label} screenshot (opens preview)`,
    );
  }
  if (moveFocus) button.focus();
}

if (viewTabs.length > 0) {
  activateViewTab(viewTabs[0], false);
}

for (let index = 0; index < viewTabs.length; index++) {
  const button = viewTabs[index];
  button.addEventListener("click", () => {
    if (button.getAttribute("aria-selected") === "true") return;
    activateViewTab(button);
  });
  button.addEventListener("keydown", (event) => {
    if (event.altKey || event.ctrlKey || event.metaKey || event.shiftKey) return;
    let nextIndex = -1;
    if (event.key === "ArrowRight") nextIndex = (index + 1) % viewTabs.length;
    else if (event.key === "ArrowLeft")
      nextIndex = (index - 1 + viewTabs.length) % viewTabs.length;
    else if (event.key === "Home") nextIndex = 0;
    else if (event.key === "End") nextIndex = viewTabs.length - 1;
    if (nextIndex < 0) return;
    event.preventDefault();
    activateViewTab(viewTabs[nextIndex], true);
  });
}

const cliExamples = {
  status: {
    comment: "# Inspect AudioPilot status, device counts, and tuning as JSON",
    command: ".\\AudioPilot.Cli.exe status --json",
  },
  watch: {
    comment: "# Stream changes from the running app. Stop with Ctrl+C.",
    command: ".\\AudioPilot.Cli.exe watch --json",
  },
  app: {
    comment: "# Lower a running app's volume by 5% (or route it to a device)",
    command: ".\\AudioPilot.Cli.exe app volume adjust -5 --process game",
  },
  switch: {
    comment: "# Switch directly to a named playback device",
    command: '.\\AudioPilot.Cli.exe switch output --device "Headset"',
  },
  routine: {
    comment: "# Run a saved routine on demand with structured JSON output",
    command: '.\\AudioPilot.Cli.exe routine run "Gaming" --json',
  },
  diagnostics: {
    comment: "# Export a redacted support bundle to the current folder",
    command:
      ".\\AudioPilot.Cli.exe diagnostics export-bundle .\\audiopilot-support.zip",
  },
  completion: {
    comment: "# Generate native PowerShell tab completions (or use bash)",
    command: ".\\AudioPilot.Cli.exe completion powershell",
  },
};

const cliTabs = [...document.querySelectorAll("[data-cli-example]")];
const cliPanel = document.getElementById("cli-panel");
const cliComment = document.getElementById("cli-comment");
const cliCommand = document.getElementById("cli-command");

function activateCliTab(button, moveFocus = false) {
  const example = cliExamples[button.dataset.cliExample];
  if (!example) return;
  for (const sibling of cliTabs) {
    const selected = sibling === button;
    sibling.setAttribute("aria-selected", String(selected));
    sibling.tabIndex = selected ? 0 : -1;
  }
  if (cliPanel && button.id) {
    cliPanel.setAttribute("aria-labelledby", button.id);
  }
  if (cliComment) cliComment.textContent = example.comment;
  if (cliCommand) cliCommand.textContent = example.command;
  resetCliCopy();
  if (moveFocus) button.focus();
}

for (let index = 0; index < cliTabs.length; index++) {
  const button = cliTabs[index];
  button.addEventListener("click", () => {
    if (button.getAttribute("aria-selected") === "true") return;
    activateCliTab(button);
  });
  button.addEventListener("keydown", (event) => {
    if (event.altKey || event.ctrlKey || event.metaKey || event.shiftKey) return;
    let nextIndex = -1;
    if (event.key === "ArrowRight") nextIndex = (index + 1) % cliTabs.length;
    else if (event.key === "ArrowLeft")
      nextIndex = (index - 1 + cliTabs.length) % cliTabs.length;
    else if (event.key === "Home") nextIndex = 0;
    else if (event.key === "End") nextIndex = cliTabs.length - 1;
    if (nextIndex < 0) return;
    event.preventDefault();
    activateCliTab(cliTabs[nextIndex], true);
  });
}

function wireCopyButton(buttonId, statusId, getText, defaultLabel, successMessage) {
  const button = document.getElementById(buttonId);
  const status = document.getElementById(statusId);
  if (!button || typeof navigator.clipboard?.writeText !== "function") {
    if (button) button.hidden = true;
    return () => {};
  }
  let resetTimer = 0;
  let revision = 0;
  const resetCopyState = () => {
    revision++;
    window.clearTimeout(resetTimer);
    button.textContent = defaultLabel;
    delete button.dataset.copied;
    if (status) status.textContent = "";
  };
  button.addEventListener("click", async () => {
    resetCopyState();
    const current = revision;
    try {
      await navigator.clipboard.writeText(getText());
      if (current !== revision) return;
      button.textContent = "Copied";
      button.dataset.copied = "true";
      if (status) status.textContent = successMessage;
    } catch {
      if (current !== revision) return;
      delete button.dataset.copied;
      button.textContent = "Copy failed";
      if (status) status.textContent = "Could not copy command to clipboard.";
    }
    resetTimer = window.setTimeout(resetCopyState, 1800);
  });
  return resetCopyState;
}

const resetCliCopy = wireCopyButton(
  "copy-cli-button",
  "copy-cli-status",
  () => cliCommand?.textContent ?? "",
  "Copy command",
  "CLI command copied to clipboard.",
);

const resetVerifyCopy = wireCopyButton(
  "copy-verify-button",
  "copy-verify-status",
  () => document.getElementById("verify-snippet")?.textContent ?? "",
  "Copy",
  "SHA-256 verification command copied to clipboard.",
);

const mobileNav = document.querySelector(".mobile-nav");
if (mobileNav) {
  mobileNav.addEventListener("keydown", (event) => {
    if (event.key === "Escape" && mobileNav.open) {
      mobileNav.open = false;
      mobileNav.querySelector("summary")?.focus();
    }
  });
  function closeOnOutsideInteraction(event) {
    if (mobileNav.open && !mobileNav.contains(event.target)) {
      mobileNav.open = false;
    }
  }
  document.addEventListener("pointerdown", closeOnOutsideInteraction);
  document.addEventListener("focusin", closeOnOutsideInteraction);
  const compactHeader = window.matchMedia(
    "(max-width: 860px), (max-width: 53.75em)",
  );
  compactHeader.addEventListener?.("change", () => {
    mobileNav.open = false;
  });
  for (const link of mobileNav.querySelectorAll("a")) {
    link.addEventListener("click", () => {
      mobileNav.open = false;
    });
  }
}

const lightbox = document.getElementById("screenshot-lightbox");
const lightboxBody = lightbox?.querySelector(".lightbox-body");
const lightboxImage = document.getElementById("lightbox-image");
const lightboxTitle = document.getElementById("lightbox-title");
const lightboxOriginal = document.getElementById("lightbox-original");
const lightboxClose = document.getElementById("lightbox-close");

if (
  lightbox &&
  typeof lightbox.showModal === "function" &&
  lightboxImage &&
  lightboxTitle &&
  lightboxOriginal
) {
  for (const trigger of document.querySelectorAll('[data-lightbox="true"]')) {
    trigger.addEventListener("click", (event) => {
      if (
        event.metaKey ||
        event.ctrlKey ||
        event.shiftKey ||
        event.altKey ||
        event.button !== 0
      ) {
        return;
      }
      const href = trigger.getAttribute("href");
      if (!href || !href.startsWith("assets/")) return;
      event.preventDefault();
      lightboxImage.src = href;
      lightboxImage.alt = trigger.dataset.lightboxTitle ?? "AudioPilot screenshot";
      lightboxTitle.textContent =
        trigger.dataset.lightboxTitle ?? "AudioPilot screenshot";
      lightboxOriginal.href = href;
      if (lightboxBody) {
        lightboxBody.scrollTop = 0;
        lightboxBody.scrollLeft = 0;
      }
      lightbox.showModal();
    });
  }

  if (lightboxClose) {
    lightboxClose.addEventListener("click", () => lightbox.close());
  }

  lightbox.addEventListener("click", (event) => {
    if (event.target === lightbox) {
      lightbox.close();
    }
  });
}
