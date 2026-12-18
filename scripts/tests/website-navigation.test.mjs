import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import test from "node:test";
import { runInNewContext } from "node:vm";

const source = readFileSync(new URL("../../website/site.js", import.meta.url), "utf8");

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
    getElementById: () => null,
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
