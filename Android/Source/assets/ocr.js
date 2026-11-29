"use strict";

let worker;
let sourceModels;

async function initialize(languages, identifyLanguages) {
    try {
        if (identifyLanguages) {
            sourceModels = new Map();
            const aliases = {
                ara: "arb", chi_sim: "cmn", chi_tra: "cmn", fas: "pes", fil: "tgl",
                aze: "azj", msa: "zlm", nor: "nob", srp_latn: "srp",
                mon: "khk", pus: "pbu", uzb: "uzn"
            };
            for (const model of languages) {
                const code = aliases[model] || model;
                if (!sourceModels.has(code)) sourceModels.set(code, model);
            }
        }
        const origin = window.location.origin;
        worker = await Tesseract.createWorker(languages, 1, {
            corePath: origin + "/vendor",
            workerPath: origin + "/vendor/worker.min.js",
            langPath: origin + "/models",
            workerBlobURL: false,
            cacheMethod: "none",
            gzip: false,
            errorHandler: error => ScreenLingo.failed(String(error))
        });
        await worker.setParameters({ tessedit_pageseg_mode: "11" });
        ScreenLingo.ready();
    } catch (error) {
        ScreenLingo.failed(String(error));
    }
}

async function recognize(image) {
    try {
        const { data } = await worker.recognize(image, {}, { blocks: true, text: true });
        const lines = [];
        for (const block of data.blocks || []) {
            for (const paragraph of block.paragraphs || []) {
                for (const line of paragraph.lines || []) {
                    const text = line.text.trim();
                    if (line.bbox && /[^\s\p{Number}\p{Punctuation}\p{Symbol}]/u.test(text)) {
                        const detected = sourceModels
                            ? ScreenLingoLanguage.franc(text, { minLength: 5, only: Array.from(sourceModels.keys()) })
                            : "und";
                        const sourceModel = sourceModels && sourceModels.get(detected) || "";
                        lines.push({ text, sourceModel, x0: line.bbox.x0, y0: line.bbox.y0, x1: line.bbox.x1, y1: line.bbox.y1 });
                    }
                }
            }
        }
        ScreenLingo.result(JSON.stringify(lines));
    } catch (error) {
        ScreenLingo.failed(String(error));
    }
}
