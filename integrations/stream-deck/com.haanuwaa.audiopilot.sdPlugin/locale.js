"use strict";

// Share the same host code and per-action override mapping between Node and the inspector.
// Only these literal file names can reach require(), never raw action settings.
function feedbackLocale(info, override) {
    let language;
    try { language = JSON.parse(info || "{}")?.application?.language; } catch { /* English fallback */ }
    const code = /^(?:ar|en|de|es|fr|hi|id|it|ja|ko|pl|pt_BR|ru|th|tr|uk|zh_CN|zh_TW)$/.test(typeof override === "string" ? override : "")
        ? override : (typeof language === "string" ? language : "en");
    if (/^zh[-_](?:TW|HK|MO|Hant)(?:[-_]|$)/i.test(code)) return "zh_TW";
    if (/^zh(?:[-_](?:CN|SG|Hans)(?:[-_]|$)|$)/i.test(code)) return "zh_CN";
    if (/^pt(?:[-_]|$)/i.test(code)) return "pt_BR";
    return /^(?:ar|de|es|fr|hi|id|it|ja|ko|pl|ru|th|tr|uk)(?=[-_]|$)/i.exec(code)?.[0].toLowerCase() ?? "en";
}

if (typeof module !== "undefined") module.exports = feedbackLocale;
