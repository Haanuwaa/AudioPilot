import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import test from "node:test";
import { runInNewContext } from "node:vm";

const source = readFileSync(new URL("../../website/site.js", import.meta.url), "utf8");

const copyNode = { textContent: readFileSync(new URL("../../website/locales/en.json", import.meta.url), "utf8") };

test("the preferred hero hands off to preview controls without reverting to the dark image", () => {
  const copy = { ...JSON.parse(copyNode.textContent), root: "../", previewPrefix: "ar-" };
  const image = { src: "../assets/ar-dark.png", closest: () => null };
  const dark = Object.assign(new EventTarget(), {
    dataset: { theme: "dark" },
    setAttribute(name, value) { this[name] = value; },
    getAttribute(name) { return this[name]; },
  });
  let selectedAtHandoff;
  const ids = {
    "site-copy": { textContent: JSON.stringify(copy) },
    "hero-screenshot": image,
    "hero-preference": { remove() { selectedAtHandoff = image.src; } },
  };
  const document = Object.assign(new EventTarget(), {
    documentElement: { classList: { add() {} }, dataset: {} },
    getElementById: (id) => ids[id] ?? null,
    querySelector: () => null,
    querySelectorAll: (selector) => selector === "[data-theme]" ? [dark] : [],
  });
  const window = Object.assign(new EventTarget(), { matchMedia: () => ({ matches: true }) });
  runInNewContext(source, { document, window });
  assert.equal(selectedAtHandoff, "../assets/ar-light.png");
  assert.equal(image.alt, copy.inputAlt);
  dark.dispatchEvent(new Event("click"));
  assert.equal(image.src, "../assets/ar-dark.png");
  assert.equal(image.alt, copy.outputAlt);
});

test("language suggestions respect regional preferences without overriding a chosen page", () => {
  for (const [preference, expected] of [
    ["hi-IN", "hi"], ["id-ID", "id"], ["uk-UA", "uk"],
    ["zh-TW", "zh-Hant"], ["zh-CN", "zh-Hans"], ["pt-PT", "pt-BR"], ["en-US", null], ["nl", null],
  ]) {
    const links = ["en", "pt-BR", "zh-Hant", "zh-Hans", "hi", "id", "uk"].map((hreflang) => {
      const link = Object.assign(new EventTarget(), {
        hreflang, textContent: hreflang,
        hasAttribute: () => hreflang === "en",
        cloneNode: () => Object.assign(new EventTarget(), { hreflang, removeAttribute() {} }),
        parentElement: { prepend: (element) => links.unshift(element) },
      });
      return link;
    });
    const menu = Object.assign(new EventTarget(), { querySelectorAll: () => links });
    const document = Object.assign(new EventTarget(), {
      documentElement: { classList: { add() {} }, dataset: {} },
      getElementById: (id) => id === "site-copy" ? copyNode : null,
      querySelector: (selector) => selector === ".languages" ? menu : null,
      querySelectorAll: () => [],
    });
    const window = Object.assign(new EventTarget(), { matchMedia: () => new EventTarget() });
    const location = { hash: "#download" };
    runInNewContext(source, { document, window, location, navigator: { languages: ["bad_tag", preference] } });
    assert.equal(links.find((a) => a.className === "language-suggestion")?.hreflang ?? null, expected);
    assert.ok(links.every((link) => link.hash === "download"));
    location.hash = "#unrelated";
    window.dispatchEvent(new Event("hashchange"));
    assert.ok(links.every((link) => link.hash === ""));
  }
});

test("gallery keys keep selection, focus, caption and full-size image in sync in both directions", () => {
  for (const [dir, next, previous] of [["ltr", "ArrowRight", "ArrowLeft"], ["rtl", "ArrowLeft", "ArrowRight"]]) {
    const copy = { ...JSON.parse(copyNode.textContent), root: "../", galleryPrefix: "ar-" };
    let focused;
    const element = (dataset = {}) => Object.assign(new EventTarget(), {
      dataset,
      setAttribute(name, value) { this[name] = value; },
      toggleAttribute(name, enabled) { this[name] = enabled; },
      hasAttribute(name) { return name === "data-view-panel" && !!dataset.viewPanel; },
      classList: { toggle(_name, active) { this.active = active; } },
      focus() { focused = this; },
    });
    const names = ["mixer", "balance", "player"];
    const tabs = names.map((view) => element({ view }));
    const panels = names.flatMap((view) => [element({ viewPanel: view }), element({ viewCaption: view })]);
    const image = element();
    const full = element();
    const ids = { "site-copy": { textContent: JSON.stringify(copy) }, "detail-screenshot": image, "detail-fullsize": full };
    const document = Object.assign(new EventTarget(), {
      documentElement: { dir, classList: { add() {} }, dataset: {} },
      getElementById: (id) => ids[id] ?? null,
      querySelector: () => null,
      querySelectorAll: (s) => s === "[data-view]" ? tabs : s.includes("[data-view-panel]") ? panels : [],
    });
    const window = Object.assign(new EventTarget(), { matchMedia: () => new EventTarget() });
    runInNewContext(source, { document, window });
    focused = tabs[0];
    function check(index, file, alt) {
      assert.equal(focused, tabs[index]);
      for (const tab of tabs) {
        assert.equal(tab.tabIndex, tab === focused ? 0 : -1);
        assert.equal(tab["aria-selected"], String(tab === focused));
      }
      for (const panel of panels) {
        const selected = (panel.dataset.viewPanel ?? panel.dataset.viewCaption) === names[index];
        assert.equal(panel.inert, !selected);
        assert.equal(panel.classList.active, selected);
      }
      assert.equal(image.src, "../assets/ar-" + file);
      assert.equal(image.alt, alt);
      assert.equal(full.href, image.src);
      assert.equal(full.dataset.lightboxAlt, image.alt);
    }
    const press = (key) => focused.dispatchEvent(Object.assign(new Event("keydown"), { key }));
    check(0, "quick_mixer.png", copy.quickAlt);
    press(previous);
    check(2, "now_playing.png", copy.playerAlt);
    press("Home");
    press(next);
    check(1, "mix_balance.png", copy.balanceAlt);
    press("End");
    press(next);
    check(0, "quick_mixer.png", copy.quickAlt);
  }
});

function navigation() {
  const menu = new EventTarget();
  const link = new EventTarget();
  const viewport = new EventTarget();
  let focusCount = 0;
  const summary = { focus: () => focusCount++ };
  menu.querySelector = (selector) => selector === "summary" ? summary : null;
  menu.querySelectorAll = (selector) => selector === "a" ? [link] : [];
  menu.contains = (node) => [link, summary, menu].includes(node);
  const document = Object.assign(new EventTarget(), {
    documentElement: { classList: { add() {} }, dataset: {} },
    getElementById: (id) => id === "site-copy" ? copyNode : null,
    querySelectorAll: () => [],
    querySelector: (selector) => selector === ".mobile-nav" ? menu : null,
  });
  const window = Object.assign(new EventTarget(), {
    matchMedia: (query) => query.includes("max-width") ? viewport : new EventTarget(),
  });
  runInNewContext(source, { document, window });
  menu.open = true;
  return { menu, document, link, viewport, focusCount: () => focusCount };
}

test("Escape closes the open mobile menu and returns keyboard focus once", () => {
  const { menu, focusCount } = navigation();
  menu.dispatchEvent(Object.assign(new Event("keydown"), { key: "Tab" }));
  assert.equal(menu.open, true);
  for (let i = 0; i < 2; i++) {
    menu.dispatchEvent(Object.assign(new Event("keydown"), { key: "Escape" }));
    assert.equal(menu.open, false);
    assert.equal(focusCount(), 1);
  }
});

test("mobile navigation closes on links, outside interaction and breakpoint changes", () => {
  const { menu, document, link, viewport, focusCount } = navigation();
  for (const [target, event] of [
    [document, "focusin"], [document, "pointerdown"], [link, "click"], [viewport, "change"],
  ]) {
    menu.open = true;
    target.dispatchEvent(new Event(event));
    assert.equal(menu.open, false, event);
    assert.equal(focusCount(), 0);
  }
});

function downloadPage(change = () => {}) {
  const element = (props = {}) => Object.assign(new EventTarget(), { dataset: {}, ...props });
  const packages = {};
  const ids = {
    "site-copy": copyNode,
    architecture: element({ value: "x64" }),
    "verify-package": element({ value: "installer", hidden: true }),
    "verify-snippet": element({ dataset: { version: "1.2.3" }, textContent: "fallback" }),
    "copy-verify-button": element(),
    "copy-verify-status": element(),
  };
  let index = 0;
  const buttons = ["x64", "x86", "arm64"].map((arch) => {
    packages[arch] = {};
    for (const [kind, suffix] of Object.entries({
      installer: arch + ".msi",
      framework: "FrameworkDependent-win-" + arch + ".zip",
      portable: "SelfContained-win-" + arch + ".zip",
    })) {
      packages[arch][kind] = {
        url: "https://github.com/Haanuwaa/AudioPilot/releases/download/v1.2.3/AudioPilot-1.2.3-" + suffix,
        sha256: String(++index).repeat(64),
        size: index + " MB",
      };
      ids[kind + "-download"] = element({ firstChild: {} });
      ids[kind + "-size"] = element();
    }
    return element({
      dataset: { arch },
      getAttribute(key) { return this[key]; },
      setAttribute(key, value) { this[key] = value; },
    });
  });
  change(packages);
  ids["release-data"] = { textContent: JSON.stringify(packages) };
  const document = {
    documentElement: { classList: { add() {} }, dataset: {} },
    getElementById: (id) => ids[id],
    querySelector: () => null,
    querySelectorAll: (key) => ({
      "[data-arch]": buttons,
      "[data-arch-enhanced]": [ids["verify-package"]],
    })[key] ?? [],
  };
  const window = element({ matchMedia: () => element(), clearTimeout, setTimeout });
  const clipboard = { writeText: async () => {} };
  runInNewContext(source, { document, window, navigator: { clipboard } });
  window.dispatchEvent(new Event("pageshow"));
  return { ids, buttons, packages, clipboard };
}

test("each verification command follows the selected file and architecture", () => {
  const { ids, buttons, packages } = downloadPage();
  for (const button of buttons) {
    button.dispatchEvent(new Event("click"));
    const arch = button.dataset.arch;
    for (const [kind, pkg] of Object.entries(packages[arch])) {
      ids["verify-package"].value = kind;
      ids["verify-package"].dispatchEvent(new Event("change"));
      assert.equal(ids[kind + "-download"].href, pkg.url);
      const command = ids["verify-snippet"].textContent;
      assert.ok(command.includes(pkg.url.split("/").pop()));
      assert.ok(command.endsWith("-eq '" + pkg.sha256 + "'"));
    }
  }
});

test("malformed release data cannot replace the static verification pair", () => {
  for (const change of [
    (data) => { data.x64.installer.sha256 = "'"; },
    (data) => { data.x64.portable.url = data.x86.portable.url; },
  ]) {
    const { ids } = downloadPage(change);
    assert.equal(ids["verify-package"].hidden, true);
    assert.equal(ids["verify-snippet"].textContent, "fallback");
  }
});

test("a late clipboard result cannot confirm a different package", async () => {
  const { ids, buttons, clipboard } = downloadPage();
  let finish;
  clipboard.writeText = () => new Promise((resolve) => { finish = resolve; });
  ids["copy-verify-button"].dispatchEvent(new Event("click"));
  buttons[1].dispatchEvent(new Event("click"));
  finish();
  await new Promise((resolve) => setImmediate(resolve));
  assert.equal(ids["copy-verify-status"].textContent, "");
  assert.equal(ids["copy-verify-button"].textContent, "Copy");
});
