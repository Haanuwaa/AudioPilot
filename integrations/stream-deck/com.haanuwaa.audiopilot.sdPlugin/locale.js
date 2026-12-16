"use strict";

// Share the same host code and per-action override mapping between Node and the inspector.
// Only these literal file names can reach require(), never raw action settings.
function feedbackLocale(info, override) {
    let language;
    try { language = JSON.parse(info || "{}")?.application?.language; } catch { /* English fallback */ }
    const code = /^(?:en|de|es|fr|ja|pt_BR|ru|zh_CN)$/.test(typeof override === "string" ? override : "")
        ? override : (typeof language === "string" ? language : "en");
    if (/^zh(?:[-_](?:CN|Hans)(?:[-_]|$)|$)/i.test(code)) return "zh_CN";
    if (/^pt(?:[-_]|$)/i.test(code)) return "pt_BR";
    return /^(?:de|es|fr|ja|ru)(?=[-_]|$)/i.exec(code)?.[0].toLowerCase() ?? "en";
}

if (typeof module !== "undefined") module.exports = feedbackLocale;
