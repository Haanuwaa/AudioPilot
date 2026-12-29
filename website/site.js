"use strict";

const copy = JSON.parse(document.getElementById("site-copy").textContent);
const rtl = document.documentElement.dir === "rtl";
const imageRoot = copy.root + "assets/";
const galleryRoot = imageRoot + copy.galleryPrefix;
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
  x64: copy.mostWindowsPCs,
  arm64: copy.armHint,
  x86: copy.x86Hint,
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
    installer: copy.downloadInstaller.replace("{arch}", label),
    framework: copy.downloadFramework.replace("{arch}", label),
    portable: copy.downloadPortable.replace("{arch}", label),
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
    archStatus.textContent = copy.archStatus
      .replace("{arch}", label)
      .replace("{description}", archDescriptions[arch]);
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
  const input = normalized === "light";
  const preview = `${imageRoot}${copy.previewPrefix}${normalized}.png`;
  image.src = preview;
  image.alt = input ? copy.inputAlt : copy.outputAlt;
  const shell = image.closest(".window-shell");
  if (shell) {
    shell.dataset.previewTheme = normalized;
  }
  const windowTitle = document.getElementById("hero-window-title");
  if (windowTitle) {
    windowTitle.textContent = input ? copy.inputName : copy.audiopilotOutput;
  }
  const fullsize = document.getElementById("hero-fullsize");
  if (fullsize) {
    fullsize.href = preview;
    fullsize.dataset.lightboxTitle = input ? copy.inputLightTitle : copy.audiopilotOutputDark;
    fullsize.dataset.lightboxAlt = image.alt;
    fullsize.setAttribute(
      "aria-label",
      copy.preview.replace("{name}", input ? copy.inputLight : copy.outputDark),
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
        ? copy.exampleInput
        : copy.exampleOutput,
    );
  }
  if (shortcutCaption) {
    shortcutCaption.textContent =
      normalized === "light"
        ? copy.cycleInput
        : copy.cycleOutput;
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
      ? copy.switchToDarkTheme
      : copy.switchToLightTheme;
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

const initialTheme = getCurrentSiteTheme();
syncThemeChrome(initialTheme);
if (initialTheme === "light") setHeroPreviewTheme(initialTheme);
// The browser chose the first image. Let the preview controls own subsequent changes.
document.getElementById("hero-preference")?.remove();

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
    setHeroPreviewTheme(event.matches ? "light" : "dark");
  });
}

const views = {
  mixer: {
    label: copy.quickName,
    image: "quick_mixer.png",
    alt: copy.quickAlt,
  },
  routines: {
    label: copy.routines,
    image: "routines_dashboard.png",
    alt: copy.routineAlt,
  },
  input: {
    label: copy.recordingName,
    image: "recording_mixer.png",
    alt: copy.recordingAlt,
  },
  picker: {
    label: copy.devicePicker,
    image: "device_picker.png",
    alt: copy.pickerAlt,
  },
  balance: {
    label: copy.balanceName,
    image: "mix_balance.png",
    alt: copy.balanceAlt,
  },
  player: {
    label: copy.playerName,
    image: "now_playing.png",
    alt: copy.playerAlt,
  },
  diagnostics: {
    label: copy.diagnostics,
    image: "diagnostics.png",
    alt: copy.diagAlt,
  },
  settings: {
    label: copy.settings,
    image: "settings.png",
    alt: copy.optionsAlt,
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
    image.src = `${galleryRoot}${view.image}`;
    image.alt = view.alt;
  }
  const detailTitle = document.getElementById("detail-window-title");
  if (detailTitle) {
    detailTitle.textContent = `AudioPilot · ${view.label}`;
  }
  const fullsize = document.getElementById("detail-fullsize");
  if (fullsize) {
    fullsize.href = `${galleryRoot}${view.image}`;
    fullsize.dataset.lightboxTitle = `AudioPilot · ${view.label}`;
    fullsize.dataset.lightboxAlt = view.alt;
    fullsize.setAttribute(
      "aria-label",
      copy.preview.replace("{name}", view.label),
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
    if (event.key === (rtl ? "ArrowLeft" : "ArrowRight")) nextIndex = (index + 1) % viewTabs.length;
    else if (event.key === (rtl ? "ArrowRight" : "ArrowLeft"))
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
    comment: copy.commentStatus,
    command: ".\\AudioPilot.Cli.exe status --json",
  },
  watch: {
    comment: copy.commentWatch,
    command: ".\\AudioPilot.Cli.exe watch --json",
  },
  app: {
    comment: copy.commentApp,
    command: ".\\AudioPilot.Cli.exe app volume adjust -5 --process game",
  },
  switch: {
    comment: copy.commentDevice,
    command: '.\\AudioPilot.Cli.exe switch output --device "Headset"',
  },
  routine: {
    comment: copy.commentRoutine,
    command: '.\\AudioPilot.Cli.exe routine run "Gaming" --json',
  },
  diagnostics: {
    comment: copy.commentDiagnostics,
    command:
      ".\\AudioPilot.Cli.exe diagnostics export-bundle .\\audiopilot-support.zip",
  },
  completion: {
    comment: copy.commentCompletion,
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
    if (event.key === (rtl ? "ArrowLeft" : "ArrowRight")) nextIndex = (index + 1) % cliTabs.length;
    else if (event.key === (rtl ? "ArrowRight" : "ArrowLeft"))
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
      button.textContent = copy.copied;
      button.dataset.copied = "true";
      if (status) status.textContent = successMessage;
    } catch {
      if (current !== revision) return;
      delete button.dataset.copied;
      button.textContent = copy.copyError;
      if (status) status.textContent = copy.copyHint;
    }
    resetTimer = window.setTimeout(resetCopyState, 1800);
  });
  return resetCopyState;
}

const resetCliCopy = wireCopyButton(
  "copy-cli-button",
  "copy-cli-status",
  () => cliCommand?.textContent ?? "",
  copy.copyCommand,
  copy.cliCopied,
);

const resetVerifyCopy = wireCopyButton(
  "copy-verify-button",
  "copy-verify-status",
  () => document.getElementById("verify-snippet")?.textContent ?? "",
  copy.copy,
  copy.verifyCopied,
);

const languagePicker = document.querySelector(".languages");
if (languagePicker) {
  const choices = [...languagePicker.querySelectorAll("a[hreflang]")];
  // Offer a browser preference inside the menu. Explicit links always win.
  for (const tag of navigator.languages ?? []) {
    let language;
    try {
      language = new Intl.Locale(tag);
    } catch {
      continue;
    }
    const code = language.language === "zh"
      ? "zh-" + language.maximize().script
      : language.language === "pt" ? "pt-BR" : language.language;
    const preferred = choices.find((a) => a.hreflang === code);
    if (!preferred) continue;
    if (!preferred.hasAttribute("aria-current")) {
      const suggestion = preferred.cloneNode(false);
      suggestion.removeAttribute("lang");
      suggestion.className = "language-suggestion";
      suggestion.textContent = copy.suggest.replace("{language}", preferred.textContent);
      preferred.parentElement.prepend(suggestion);
    }
    break;
  }
  function preserveSection() {
    const id = location.hash.slice(1);
    const section = ["main", "features", "cli", "download", "faq"].includes(id) ? id : "";
    for (const link of languagePicker.querySelectorAll("a")) link.hash = section;
  }
  preserveSection();
  window.addEventListener("hashchange", preserveSection);
}

function wireMenu(menu) {
  if (!menu) return;
  menu.addEventListener("keydown", (event) => {
    if (event.key === "Escape" && menu.open) {
      menu.open = false;
      menu.querySelector("summary")?.focus();
    }
  });
  function closeOnOutsideInteraction(event) {
    if (menu.open && !menu.contains(event.target)) {
      menu.open = false;
    }
  }
  document.addEventListener("pointerdown", closeOnOutsideInteraction);
  document.addEventListener("focusin", closeOnOutsideInteraction);
  const compactHeader = window.matchMedia(
    "(max-width: 1100px), (max-width: 68.75em)",
  );
  compactHeader.addEventListener?.("change", () => {
    menu.open = false;
  });
  for (const link of menu.querySelectorAll("a")) {
    link.addEventListener("click", () => {
      menu.open = false;
    });
  }
}

wireMenu(document.querySelector(".mobile-nav"));
wireMenu(languagePicker);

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
      if (!href || !href.startsWith(imageRoot)) return;
      event.preventDefault();
      lightboxImage.src = href;
      lightboxImage.alt = trigger.dataset.lightboxAlt ?? trigger.dataset.lightboxTitle ?? copy.screenshot;
      lightboxTitle.textContent =
        trigger.dataset.lightboxTitle ?? copy.screenshot;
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
