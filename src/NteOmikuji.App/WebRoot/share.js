// Draws share images on a canvas, so a saved file looks the same on any screen.
window.nteShare = (() => {
    const FONT = '"Microsoft JhengHei UI","Microsoft JhengHei","Yu Gothic UI","Segoe UI",sans-serif';
    const THEMES = {
        sakura: {
            bg: "#f9f3f1", surface: "#fefbfa", surface2: "#f7eeec", border: "#eee2df", text: "#4d4240", muted: "#756663",
            accent: "#96606d", soft: "#f7e7e7", bar: "#b4838d", track: "#f1e4e2", petal: "#c7a0a8",
            silver: "#e8ebef", silverLine: "#98a0ab", silverInk: "#3a4049", warn: "#f6efdf", warnInk: "#6f5b2c",
        },
        sumi: {
            bg: "#2c2728", surface: "#362f30", surface2: "#3f3839", border: "#4d4445", text: "#f2e9e6", muted: "#bcaeab",
            accent: "#dcb0b7", soft: "#4d3b3f", bar: "#c79aa3", track: "#4a4142", petal: "#dcb0b7",
            silver: "#4a4d52", silverLine: "#9aa1ab", silverInk: "#eef0f3", warn: "#4d4430", warnInk: "#f1e2b8",
        },
    };
    // Japanese traditional colors, matching the app's luck tags, worst tier first.
    const TIERS = [
        { fill: "#433634", ink: "#fff1cf", line: "#6f514c" },
        { fill: "#543f32", ink: "#fff1cf", line: "#6f514c" },
        { fill: "#6a4d32", ink: "#fff1cf", line: "#6f514c" },
        null,
        { fill: "#fff1cf", ink: "#543f32", line: "#f8b400" },
        { fill: "#ffd700", ink: "#543f32", line: null },
        { fill: "#f8b400", ink: "#433634", line: null },
    ];
    const GOLD = "#f8b400";
    const LIMIT_TINT = "#fff1cf";
    const LIMIT_INK = "#543f32";
    const STEPS = ["−2σ", "−1σ", "−0.5σ", "+0.5σ", "+1σ", "+2σ"];
    const STEP_AT = [-2, -1, -0.5, 0.5, 1, 2];
    const SIZES = { overview: [1920, 1080], luck: [1080, 1080] };
    const POOL_WIDTH = 1080, POOL_MIN_HEIGHT = 760, POOL_MAX_HEIGHT = 1350, BAR_ROW = 54;

    let ctx, theme, words = {};

    /** Text in the interface language, with {0}-style slots filled. A missing key shows itself. */
    const t = (key, ...args) => (words[key] ?? key).replace(/\{(\d+)\}/g, (slot, index) => args[index] ?? slot);
    const atLeast = (value, lowerBound) => lowerBound ? t("atLeast", value) : `${value}`;
    const joined = parts => parts.filter(Boolean).join(t("separator"));

    const font = (size, weight = 400) => { ctx.font = `${weight} ${size}px ${FONT}`; };

    function text(value, x, y, size, color, { weight = 400, align = "left", max } = {}) {
        font(size, weight);
        ctx.fillStyle = color;
        ctx.textAlign = align;
        ctx.textBaseline = "alphabetic";
        ctx.fillText(max ? fit(value, max) : value, x, y);
    }

    function fit(value, max) {
        if (ctx.measureText(value).width <= max) return value;
        let cut = value;
        while (cut.length > 1 && ctx.measureText(cut + "…").width > max) cut = cut.slice(0, -1);
        return cut + "…";
    }

    function width(value, size, weight = 400) {
        font(size, weight);
        return ctx.measureText(value).width;
    }

    function box(x, y, w, h, radius, fill, line) {
        ctx.beginPath();
        ctx.roundRect(x, y, w, h, radius);
        if (fill) { ctx.fillStyle = fill; ctx.fill(); }
        if (line) { ctx.strokeStyle = line; ctx.lineWidth = 2; ctx.stroke(); }
    }

    const tierStyle = tier => TIERS[tier] ?? { fill: theme.surface2, ink: theme.text, line: theme.border };

    /** Draws a tag ending at x when right-aligned. Returns its width. */
    function tag(label, tier, x, y, size, { right = false } = {}) {
        const style = tierStyle(tier);
        const pad = size * 0.72;
        const w = width(label, size, 700) + pad * 2;
        const h = size * 1.62;
        const left = right ? x - w : x;
        box(left, y, w, h, h / 2, style.fill, style.line);
        text(label, left + w / 2, y + h / 2 + size * 0.36, size, style.ink, { weight: 700, align: "center" });
        return w;
    }

    function note(label, x, y, size, { right = false } = {}) {
        const pad = size * 0.72;
        const w = width(label, size, 500) + pad * 2;
        const h = size * 1.62;
        box(right ? x - w : x, y, w, h, h / 2, null, theme.border);
        text(label, (right ? x - w : x) + w / 2, y + h / 2 + size * 0.36, size, theme.muted, { weight: 500, align: "center" });
    }

    /** Returns the tag's width, so text beside it can stop short of it. */
    function poolTag(pool, x, y, size) {
        if (pool.luck) return tag(pool.luck.label, pool.luck.tier, x, y, size, { right: true });
        note(pool.luckNote ?? "—", x, y, size, { right: true });
        return width(pool.luckNote ?? "—", size, 500) + size * 1.44;
    }

    /** A five-petal blossom, the one decoration, kept faint behind the content. */
    function blossom(x, y, radius, alpha, turn = 0) {
        ctx.save();
        ctx.translate(x, y);
        ctx.rotate(turn);
        ctx.globalAlpha = alpha;
        ctx.fillStyle = theme.petal;
        for (let i = 0; i < 5; i++) {
            ctx.rotate(Math.PI * 2 / 5);
            ctx.beginPath();
            ctx.moveTo(0, 0);
            ctx.bezierCurveTo(radius * 0.62, -radius * 0.32, radius * 0.6, -radius * 0.92, radius * 0.1, -radius);
            ctx.lineTo(0, -radius * 0.86);
            ctx.lineTo(-radius * 0.1, -radius);
            ctx.bezierCurveTo(-radius * 0.6, -radius * 0.92, -radius * 0.62, -radius * 0.32, 0, 0);
            ctx.fill();
        }
        ctx.restore();
    }

    function background(w, h) {
        ctx.fillStyle = theme.bg;
        ctx.fillRect(0, 0, w, h);
        const faint = theme === THEMES.sumi ? 0.6 : 1;
        blossom(w - 70, 60, 170, 0.14 * faint, 0.3);
        blossom(w - 300, 26, 66, 0.12 * faint, 1.1);
        blossom(44, h - 34, 92, 0.1 * faint, 0.7);
    }

    const day = stamp => stamp?.slice(0, 10).replaceAll("-", "/") ?? "";

    function period(first, last) {
        if (!first) return "";
        return day(first) === day(last) ? day(first) : `${day(first)} – ${day(last)}`;
    }

    const number = value => value.toLocaleString("en-US");
    const signed = value => `${value >= 0 ? "+" : "−"}${Math.abs(value).toFixed(2)}σ`;

    function footer(card, w, h, margin, explain) {
        text(explain, margin, h - 30, 20, theme.muted, { max: w - margin * 2 - 400 });
        text(card.footer, w - margin, h - 30, 20, theme.muted, { align: "right" });
    }

    /** Pulls toward the guarantee, with the point where the odds rise marked. */
    function pityMeter(status, label, x, y, w) {
        text(label, x, y, 22, theme.muted);
        text(`${atLeast(status.current, status.isLowerBound)} / ${status.threshold}`, x + w, y, 22, theme.text, { weight: 600, align: "right" });
        const top = y + 12;
        box(x, top, w, 14, 7, theme.track);
        const progress = Math.min(1, status.current / status.threshold);
        if (progress > 0) box(x, top, Math.max(14, w * progress), 14, 7, theme.bar);
        if (status.risesFrom) {
            const at = x + w * status.risesFrom / status.threshold;
            ctx.fillStyle = theme.text;
            ctx.fillRect(at - 1.5, top - 4, 3, 22);
        }
    }

    function drawOverview(card, w, h) {
        const margin = 56;
        background(w, h);
        text(t("title"), margin, 92, 56, theme.text, { weight: 700 });
        const facts = [period(card.firstDate, card.lastDate), t("pulls", number(card.totalPulls)), t("topCount", card.totalTop), t("limitedCount", card.totalLimited)];
        if (card.maskedUid) facts.push(`UID ${card.maskedUid}`);
        text(joined(facts), margin, 138, 26, theme.muted);

        if (card.overall) {
            const size = 44;
            tag(card.overall.label, card.overall.tier, w - margin, 42, size, { right: true });
            const tagWidth = width(card.overall.label, size, 700) + size * 1.44;
            text(signed(card.overall.sigma), w - margin - tagWidth - 24, 92, 44, theme.text, { weight: 700, align: "right" });
            text(t("overallLuck", card.overall.hits, card.overall.expected.toFixed(1), card.overall.standardDeviation.toFixed(1), card.overall.topText), w - margin, 138, 24, theme.muted, { align: "right" });
        }

        const scaleY = 164, scaleH = 48, cell = (w - margin * 2) / 7;
        card.tierLabels.forEach((label, tier) => {
            const active = card.overall?.tier === tier;
            const style = active ? tierStyle(tier) : { fill: theme.surface2, ink: theme.muted };
            ctx.beginPath();
            const radii = tier === 0 ? [10, 0, 0, 10] : tier === 6 ? [0, 10, 10, 0] : 0;
            ctx.roundRect(margin + tier * cell + 1, scaleY, cell - 2, scaleH, radii);
            ctx.fillStyle = style.fill;
            ctx.fill();
            text(label, margin + tier * cell + cell / 2, scaleY + 33, 24, style.ink, { weight: active ? 700 : 500, align: "center" });
        });

        const gap = 24, top = 236, bottom = h - 66;
        const column = (w - margin * 2 - gap * 2) / 3;
        card.pools.forEach((pool, index) => poolColumn(pool, margin + index * (column + gap), top, column, bottom - top));
        footer(card, w, h, margin, t("footerOverview"));
    }

    function poolColumn(pool, x, y, w, h) {
        const pad = 28, inner = w - pad * 2;
        box(x, y, w, h, 18, theme.surface, theme.border);
        const tagWidth = poolTag(pool, x + w - pad, y + 22, 24);
        // Longer names, as in English, shrink before they run under the tag.
        let labelSize = 36;
        while (labelSize > 26 && width(pool.label, labelSize, 700) > inner - tagWidth - 12) labelSize -= 2;
        text(pool.label, x + pad, y + 54, labelSize, theme.text, { weight: 700, max: inner - tagWidth - 12 });
        if (pool.totalPulls === 0) {
            text(t("noRecords"), x + w / 2, y + h / 2, 28, theme.muted, { align: "center" });
            return;
        }

        const pullsText = number(pool.totalPulls);
        // A long count shrinks rather than running into the figures beside it.
        let pullsSize = 64;
        while (pullsSize > 36 && width(pullsText, pullsSize, 700) + 42 > inner * 0.42) pullsSize -= 2;
        text(pullsText, x + pad, y + 130, pullsSize, theme.accent, { weight: 700 });
        text(t("pullUnit"), x + pad + width(pullsText, pullsSize, 700) + 8, y + 130, 26, theme.muted);
        const average = [t("average"), pool.average?.toFixed(1) ?? "—"];
        const stats = pool.limitedCount === null
            ? [[pool.topLabel, `${pool.topCount}`], average]
            : pool.targetLabel !== "S"
                ? [[t("limited"), `${pool.limitedCount}`], [pool.topLabel, `${pool.topCount}`], average]
                : [[pool.topLabel, `${pool.topCount}`], [t("limited"), `${pool.limitedCount}`], average];
        const statsX = x + pad + inner * 0.44, cell = inner * 0.56 / 3;
        stats.forEach(([label, value], index) => {
            text(label, statsX + index * cell, y + 92, 21, theme.muted);
            text(value, statsX + index * cell, y + 130, 32, theme.text, { weight: 650 });
        });

        let cursor = y + 178;
        if (pool.limitedPity) {
            pityMeter(pool.limitedPity, t("pityLimited"), x + pad, cursor, inner);
            cursor += 56;
        }
        if (pool.pity) {
            pityMeter(pool.pity, t("pitySince", pool.topLabel), x + pad, cursor, inner);
            cursor += 56;
        }

        const exact = pool.rewards.filter(reward => !reward.atLeast);
        const stripH = 84;
        const chipsBottom = y + h - pad + 8 - (exact.length > 0 ? stripH + 12 : 0);
        text(t("historySmall", pool.targetLabel), x + pad, cursor + 4, 21, theme.muted, { max: inner });
        chips(pool.rewards, x + pad, cursor + 18, inner, chipsBottom);
        if (exact.length > 0) {
            const fastest = exact.reduce((best, reward) => reward.pulls < best.pulls ? reward : best);
            const slowest = exact.reduce((worst, reward) => reward.pulls >= worst.pulls ? reward : worst);
            const half = (inner - 10) / 2, stripY = y + h - pad + 8 - stripH;
            extreme(t("fastest"), fastest, x + pad, stripY, half, stripH);
            extreme(t("slowest"), slowest, x + pad + half + 10, stripY, half, stripH);
        }
    }

    function extreme(label, reward, x, y, w, h) {
        box(x, y, w, h, 12, theme.surface2);
        text(label, x + 16, y + 34, 22, theme.muted);
        const value = t("pulls", reward.pulls);
        text(value, x + w - 16, y + 34, 26, theme.text, { weight: 700, align: "right" });
        text(reward.name, x + 16, y + 68, 23, theme.text, { max: w - 32 });
    }

    /** Picks the largest size and most columns where every reward fits whole. Failing that, names shorten before rewards go missing. */
    function chipGrid(rewards, w, room) {
        const gap = 6;
        const rowsFit = (rows, height) => rows * height + (rows - 1) * gap <= room;
        for (const size of [32, 30, 28, 26, 24, 23, 22]) {
            const height = Math.round(size * 1.74);
            const widest = Math.max(...rewards.map(reward =>
                width(reward.name, size) + width(`${reward.atLeast ? "≥" : ""}${reward.pulls}`, size, 700) + size * 1.5));
            for (const columns of [3, 2]) {
                const fit = Math.min(columns, rewards.length);
                if (widest <= (w - gap * (fit - 1)) / fit && rowsFit(Math.ceil(rewards.length / fit), height)) {
                    return { size, height, gap, columns: fit };
                }
            }
        }
        return { size: 22, height: 38, gap, columns: Math.min(3, rewards.length) };
    }

    /** Rewards as name and pulls in even columns, gold when limited. A short last row stays on the columns above it. */
    function chips(rewards, x, y, w, bottom) {
        if (rewards.length === 0) return;
        const { size, height, gap, columns } = chipGrid(rewards, w, bottom - y);
        const capacity = Math.max(1, Math.floor((bottom - y + gap) / (height + gap))) * columns;
        const clipped = rewards.length > capacity;
        const shown = clipped ? rewards.slice(0, capacity - 1) : rewards;
        const cell = (w - gap * (columns - 1)) / columns;
        const place = index => ({
            cx: x + (index % columns) * (cell + gap),
            cy: y + Math.floor(index / columns) * (height + gap),
        });
        shown.forEach((reward, index) => {
            const { cx, cy } = place(index);
            box(cx, cy, cell, height, 10, reward.limited ? LIMIT_TINT : theme.surface2, reward.limited ? GOLD : null);
            const ink = reward.limited ? LIMIT_INK : theme.text;
            const baseline = cy + height / 2 + size * 0.36;
            const value = `${reward.atLeast ? "≥" : ""}${reward.pulls}`;
            text(reward.name, cx + size * 0.5, baseline, size, ink, { max: cell - size * 1.5 - width(value, size, 700) });
            text(value, cx + cell - size * 0.5, baseline, size, ink, { weight: 700, align: "right" });
        });
        if (clipped) {
            const { cx, cy } = place(shown.length);
            text(t("more", rewards.length - shown.length), cx + cell / 2, cy + height / 2 + 8, 22, theme.muted, { align: "center" });
        }
    }

    /** Draws overall luck, or one pool's or event's when one is given. */
    function drawLuck(card, pool, w, h) {
        const margin = 72;
        background(w, h);
        text(pool ? t("poolLuck", pool.label) : t("luckTitle"), margin, 104, 44, theme.text, { weight: 700, max: w - margin * 2 - 260 });
        const facts = pool
            ? [pool.context, period(pool.firstDate, pool.lastDate), t("pulls", number(pool.totalPulls))]
            : [period(card.firstDate, card.lastDate), t("pulls", number(card.totalPulls))];
        if (card.maskedUid) facts.push(`UID ${card.maskedUid}`);
        text(joined(facts), margin, 146, 26, theme.muted, { max: w - margin * 2 });

        const luck = pool ? pool.luck : card.overall;
        if (!luck) {
            text(pool?.luckNote ?? t("noRecords"), w / 2, h / 2, 44, theme.muted, { align: "center" });
            footer(card, w, h, margin, "");
            return;
        }
        const size = 118;
        tag(luck.label, luck.tier, margin, 182, size);
        const tagWidth = width(luck.label, size, 700) + size * 1.44;
        text(signed(luck.sigma), margin + tagWidth + 36, 268, 72, theme.text, { weight: 700 });
        text(t("theory", luck.topText), margin + tagWidth + 38, 318, 30, theme.muted);
        text(t("actual", luck.hits, luck.expected.toFixed(1), luck.standardDeviation.toFixed(1)), margin, 412, 32, theme.text);

        bell(luck.sigma, luck.tier, margin, 440, w - margin * 2, 300, card.tierLabels);

        const rowsTop = 800, rowH = 72;
        const row = (index, label, draw) => {
            const y = rowsTop + index * rowH;
            box(margin, y, w - margin * 2, rowH - 10, 12, theme.surface, theme.border);
            text(label, margin + 24, y + 42, 30, theme.text, { weight: 650 });
            draw(y);
        };
        if (pool) {
            const target = pool.kind === "ArcMiracleBox" ? t("limited") : "S";
            const meter = pool.limitedPity ?? pool.pity;
            const values = [
                [t("totalPulls"), t("pulls", number(pool.totalPulls))],
                [t("countOf", target), t("items", luck.hits)],
                [t("carried"), pool.context
                    ? t("carriedRange", pool.carriedPulls, pool.endedPulls)
                    : meter ? t("meter", atLeast(meter.current, meter.isLowerBound), meter.threshold) : "—"],
            ];
            values.forEach(([label, value], index) => row(index, label, y =>
                text(value, w - margin - 24, y + 41, 28, theme.text, { weight: 600, align: "right" })));
        } else {
            card.pools.forEach((item, index) => row(index, item.label, y => {
                const score = item.luck;
                const detail = score
                    ? t("poolLuckLine", score.hits, score.expected.toFixed(1), signed(score.sigma), score.topText)
                    : item.totalPulls > 0 ? t("pulls", number(item.totalPulls)) : "";
                const tagLabel = score?.label ?? item.luckNote ?? "—";
                const tagW = width(tagLabel, 24, 700) + 24 * 1.44;
                text(detail, w - margin - 20 - tagW - 28, y + 41, 26, theme.muted, { align: "right" });
                poolTag(item, w - margin - 20, y + 12, 24);
            }));
        }
        footer(card, w, h, margin, t("footerLuck"));
    }

    /** The bell of outcomes for this many pulls, shaded by tier, with the player marked. */
    function bell(sigma, tier, x, y, w, h, labels) {
        const range = 3.2, baseline = y + h - 46, labelY = y + 24;
        const toX = z => x + (z + range) / (range * 2) * w;
        const curve = z => Math.exp(-z * z / 2);
        const top = y + 58, height = baseline - top;
        const bands = [-range, ...STEP_AT, range];
        for (let band = 0; band < 7; band++) {
            const style = tierStyle(band);
            const from = bands[band], to = bands[band + 1];
            ctx.beginPath();
            ctx.moveTo(toX(from), baseline);
            for (let z = from; z <= to; z += 0.02) ctx.lineTo(toX(z), baseline - curve(z) * height);
            ctx.lineTo(toX(to), baseline - curve(to) * height);
            ctx.lineTo(toX(to), baseline);
            ctx.closePath();
            ctx.fillStyle = band === 3 ? theme.track : style.fill;
            ctx.fill();
            ctx.strokeStyle = theme.bg;
            ctx.lineWidth = 2;
            ctx.stroke();
        }
        ctx.fillStyle = theme.border;
        ctx.fillRect(x, baseline, w, 2);
        STEPS.forEach((step, index) => {
            const at = toX(STEP_AT[index]);
            ctx.fillStyle = theme.muted;
            ctx.fillRect(at - 1, baseline, 2, 10);
            // The two innermost marks sit too close for full labels at this size.
            if (Math.abs(STEP_AT[index]) !== 0.5) text(step, at, baseline + 34, 22, theme.muted, { align: "center" });
        });
        text("±0.5σ", toX(0), baseline + 34, 22, theme.muted, { align: "center" });

        const clamped = Math.max(-range + 0.08, Math.min(range - 0.08, sigma));
        const markX = toX(clamped);
        const markTop = labelY - 8;
        ctx.fillStyle = theme.text;
        ctx.fillRect(markX - 2, markTop, 4, baseline - markTop);
        ctx.beginPath();
        ctx.arc(markX, markTop, 9, 0, Math.PI * 2);
        ctx.fill();
        const onLeft = markX > x + w * 0.72;
        text(t("youAreHere", labels[tier]), markX + (onLeft ? -18 : 18), labelY, 26, theme.text, { weight: 700, align: onLeft ? "right" : "left" });
    }

    function drawPool(card, pool, w, h) {
        const margin = 64;
        background(w, h);
        text(pool.label, margin, 104, 60, theme.text, { weight: 700, max: w - margin * 2 - (pool.context ? 0 : 200) });
        if (pool.luck) tag(pool.luck.label, pool.luck.tier, w - margin, 54, 40, { right: true });
        else if (pool.luckNote) note(pool.luckNote, w - margin, 62, 30, { right: true });
        const facts = [pool.context, period(pool.firstDate, pool.lastDate)];
        if (pool.luck) facts.push(t("poolFacts", pool.luck.hits, pool.luck.expected.toFixed(1), pool.luck.standardDeviation.toFixed(1), signed(pool.luck.sigma), pool.luck.topText));
        if (card.maskedUid) facts.push(`UID ${card.maskedUid}`);
        // A smaller line beats cutting off the end of it.
        const line = joined(facts);
        let factsSize = 25;
        while (factsSize > 19 && width(line, factsSize) > w - margin * 2) factsSize--;
        text(line, margin, 150, factsSize, theme.muted, { max: w - margin * 2 });

        if (pool.totalPulls === 0) {
            text(t("noRecords"), w / 2, h / 2, 44, theme.muted, { align: "center" });
            footer(card, w, h, margin, "");
            return;
        }

        const countS = [pool.topLabel, `${pool.topCount}`];
        const countLimited = [t("limited"), `${pool.limitedCount}`];
        const targetsLimited = pool.targetLabel !== "S";
        const tiles = [
            [t("totalPulls"), number(pool.totalPulls)],
            ...(pool.limitedCount === null
                ? [countS, [t("range"), t("rangeValue", pool.shortest ?? "—", pool.longest ?? "—")]]
                : targetsLimited ? [countLimited, countS] : [countS, countLimited]),
            [targetsLimited ? t("averageLimited") : t("averageInterval"), pool.average?.toFixed(1) ?? "—"],
        ];
        const gap = 14, tileW = (w - margin * 2 - gap * 3) / 4, tileY = 178, tileH = 122;
        tiles.forEach(([label, value], index) => {
            const x = margin + index * (tileW + gap);
            box(x, tileY, tileW, tileH, 14, theme.surface, theme.border);
            text(label, x + 20, tileY + 40, 23, theme.muted);
            text(value, x + 20, tileY + 96, 44, theme.accent, { weight: 700, max: tileW - 34 });
        });

        let cursor = tileY + tileH + 44;
        if (pool.limitedPity) {
            pityMeter(pool.limitedPity, t("pityLimited"), margin, cursor, w - margin * 2);
            cursor += 58;
        }
        if (pool.pity) {
            pityMeter(pool.pity, t("pitySince", pool.topLabel), margin, cursor, w - margin * 2);
            cursor += 58;
        }

        if (pool.context) {
            const sentence = pool.kind === "ArcMiracleBox" ? "carriedSentenceLimited" : "carriedSentenceTop";
            text(t(sentence, pool.carriedPulls, pool.endedPulls), margin, cursor, 27, theme.text, { weight: 600 });
            cursor += 44;
        }
        text(t("historyTitle", pool.targetLabel), margin, cursor + 18, 32, theme.text, { weight: 700 });
        const hasLimited = pool.targetLabel === "S" && pool.rewards.some(reward => reward.limited);
        if (hasLimited) {
            box(w - margin - 78, cursor - 2, 22, 22, 5, GOLD);
            text(t("limited"), w - margin, cursor + 16, 22, theme.muted, { align: "right" });
        }
        bars(pool, margin, cursor + 40, w - margin * 2, h - 70 - (cursor + 40));
        footer(card, w, h, margin, pool.context ? t("footerEvent") : t("footerPool"));
    }

    function bars(pool, x, y, w, h) {
        const scale = pool.scale;
        const rise = pool.risesFrom;
        const minRow = 34, maxRow = BAR_ROW;
        const capacity = Math.floor((h - 8) / minRow);
        const clipped = pool.rewards.length > capacity;
        const count = clipped ? capacity - 1 : pool.rewards.length;
        const row = Math.min(maxRow, count > 0 ? (h - 8 - (clipped ? minRow : 0)) / count : maxRow);
        const nameW = 280, valueW = 74;
        const barX = x + nameW + 12, barW = w - nameW - valueW - 24;
        const thickness = Math.min(24, row - 10);
        pool.rewards.slice(0, count).forEach((reward, index) => {
            const cy = y + index * row;
            const mid = cy + row / 2;
            text(reward.name, x, mid + 9, 25, theme.text, { max: nameW });
            box(barX, mid - thickness / 2, barW, thickness, 6, theme.track);
            const length = Math.max(thickness, barW * Math.min(1, reward.pulls / scale));
            box(barX, mid - thickness / 2, length, thickness, 6, reward.limited ? GOLD : theme.bar);
            text(`${reward.atLeast ? "≥" : ""}${reward.pulls}`, x + w, mid + 9, 26, theme.text, { weight: 700, align: "right" });
        });
        const chartBottom = y + count * row;
        if (rise) {
            const at = barX + barW * rise / scale;
            ctx.fillStyle = theme.text;
            ctx.globalAlpha = 0.55;
            ctx.fillRect(at - 1, y - 4, 2, chartBottom - y + 4);
            ctx.globalAlpha = 1;
            text(t("rise", rise), at, y - 10, 19, theme.muted, { align: "center" });
        }
        if (clipped) {
            text(t("older", pool.rewards.length - count, pool.targetLabel), x, chartBottom + 26, 23, theme.muted);
        }
    }

    const MYSTERY_TOP = 182, MYSTERY_OVERALL = 132, MYSTERY_GAP = 18, MYSTERY_ROW = 58;

    const mysteryRows = box => Math.ceil(box.prizes.length / 2);
    const mysteryCardHeight = box => 168 + mysteryRows(box) * MYSTERY_ROW + 14;

    function mysteryHeight(card) {
        const boxes = card.mysteryBoxes ?? [];
        const cards = boxes.reduce((sum, box) => sum + mysteryCardHeight(box) + MYSTERY_GAP, 0);
        // Only as tall as its boxes, so one box is not lost in empty space.
        return Math.max(420, MYSTERY_TOP + (card.mysteryOverall ? MYSTERY_OVERALL + MYSTERY_GAP : 0) + cards + 62);
    }

    /** Luck tags at the top right of a box, grand prize first, or a note when there is no luck to show. Returns their total width. */
    function mysteryTags(grand, combined, reason, right, y, size) {
        let x = right;
        if (combined) x -= tag(t("mysteryCombinedTag", combined.label), combined.tier, x, y, size, { right: true }) + 10;
        if (grand) x -= tag(t("mysteryGrandTag", grand.label), grand.tier, x, y, size, { right: true }) + 10;
        else if (reason) {
            note(reason, x, y, size, { right: true });
            x -= width(reason, size, 500) + size * 1.44 + 10;
        }
        return right - x;
    }

    const luckPart = (label, luck) => luck ? t("mysteryLuckPart", label, luck.topText, signed(luck.sigma)) : null;

    /** One box: its luck, a strip of its fifteen draws with the prizes marked, and which draw brought each prize. */
    function mysteryCard(item, x, y, w) {
        const pad = 28, inner = w - pad * 2, h = mysteryCardHeight(item);
        box(x, y, w, h, 18, theme.surface, theme.border);
        const tagsW = mysteryTags(item.grand, item.combined, item.luckNote, x + w - pad, y + 20, 22);
        // The last-draw mark sits beside the name, where it is seen before the figures.
        const pity = item.lastDraw ? t("mysteryPity") : null;
        const pityW = pity ? width(pity, 18, 700) + 22 : 0;
        const nameMax = inner - tagsW - 12 - (pity ? pityW + 12 : 0);
        text(item.name, x + pad, y + 52, 34, theme.text, { weight: 700, max: nameMax });
        if (pity) {
            const after = x + pad + Math.min(width(item.name, 34, 700), nameMax) + 12;
            box(after, y + 26, pityW, 32, 16, theme.warn);
            text(pity, after + pityW / 2, y + 48, 18, theme.warnInk, { weight: 700, align: "center" });
        }
        const facts = [t("mysteryProgress", item.pulls, item.size), item.manual ? t("mysteryManual") : null,
            luckPart(t("mysteryGrand"), item.grand), luckPart(t("mysteryWithMinor"), item.combined)];
        text(joined(facts), x + pad, y + 92, 22, theme.muted, { max: inner });

        const gap = 6, cell = (inner - gap * (item.size - 1)) / item.size, stripY = y + 110, stripH = 40;
        for (let i = 0; i < item.size; i++) {
            const cx = x + pad + i * (cell + gap);
            const mark = item.marks[i];
            const drawn = mark !== undefined;
            const fill = mark === 2 ? LIMIT_TINT : mark === 1 ? theme.silver : drawn ? theme.surface2 : null;
            const line = mark === 2 ? GOLD : mark === 1 ? theme.silverLine : drawn ? null : theme.border;
            box(cx, stripY, cell, stripH, 8, fill, line);
            const ink = mark === 2 ? LIMIT_INK : mark === 1 ? theme.silverInk : drawn ? theme.text : theme.muted;
            text(`${i + 1}`, cx + cell / 2, stripY + 27, 18, ink, { weight: mark ? 700 : 500, align: "center" });
        }

        const top = y + 168, chipGap = 10, chipW = (inner - chipGap) / 2, chipH = MYSTERY_ROW - 10;
        item.prizes.forEach((prize, index) => {
            const cx = x + pad + (index % 2) * (chipW + chipGap);
            const cy = top + Math.floor(index / 2) * MYSTERY_ROW;
            const got = prize.draw !== null && prize.draw !== undefined;
            const fill = !got ? theme.surface2 : prize.grand ? LIMIT_TINT : theme.silver;
            const line = !got ? null : prize.grand ? GOLD : theme.silverLine;
            const ink = !got ? theme.muted : prize.grand ? LIMIT_INK : theme.silverInk;
            box(cx, cy, chipW, chipH, 10, fill, line);
            const label = prize.grand ? t("mysteryGrand") : t("mysteryMinor");
            const labelW = width(label, 17, 700) + 16;
            box(cx + 12, cy + chipH / 2 - 13, labelW, 26, 13, prize.grand ? GOLD : theme.silverLine);
            text(label, cx + 12 + labelW / 2, cy + chipH / 2 + 6, 17, prize.grand ? LIMIT_INK : "#ffffff", { weight: 700, align: "center" });
            const value = got ? t("mysteryDraw", prize.draw) : t("mysteryMissing");
            const valueW = width(value, 24, 700);
            text(prize.name, cx + 12 + labelW + 10, cy + chipH / 2 + 8, 24, ink, { max: chipW - labelW - valueW - 48 });
            text(value, cx + chipW - 14, cy + chipH / 2 + 8, 24, ink, { weight: got ? 700 : 500, align: "right" });
        });
        return h;
    }

    function drawMystery(card, w, h) {
        const margin = 64;
        background(w, h);
        const boxes = card.mysteryBoxes ?? [];
        const single = boxes.length === 1 && !card.mysteryOverall;
        text(t("mysteryTitle"), margin, 104, 56, theme.text, { weight: 700, max: w - margin * 2 });
        const first = boxes.map(box => box.firstDate).filter(Boolean).sort()[0];
        const last = boxes.map(box => box.lastDate).filter(Boolean).sort().at(-1);
        const facts = single
            ? [period(first, last)]
            : [period(first, last), t("mysteryBoxes", boxes.length), t("pulls", number(boxes.reduce((sum, box) => sum + box.pulls, 0)))];
        if (card.maskedUid) facts.push(`UID ${card.maskedUid}`);
        text(joined(facts), margin, 150, 25, theme.muted, { max: w - margin * 2 });

        if (boxes.length === 0) {
            text(t("noRecords"), w / 2, h / 2, 44, theme.muted, { align: "center" });
            footer(card, w, h, margin, "");
            return;
        }

        let cursor = MYSTERY_TOP;
        const overall = card.mysteryOverall;
        if (overall) {
            box(margin, cursor, w - margin * 2, MYSTERY_OVERALL, 18, theme.soft, null);
            const tagsW = mysteryTags(overall.grand, overall.combined, null, w - margin - 28, cursor + 24, 28);
            text(t("mysteryOverall"), margin + 28, cursor + 58, 34, theme.text, { weight: 700, max: w - margin * 2 - tagsW - 68 });
            const parts = [t("mysteryBoxes", overall.boxes), t("pulls", number(overall.pulls)),
                luckPart(t("mysteryGrand"), overall.grand), luckPart(t("mysteryWithMinor"), overall.combined)];
            text(joined(parts), margin + 28, cursor + 102, 23, theme.muted, { max: w - margin * 2 - 56 });
            cursor += MYSTERY_OVERALL + MYSTERY_GAP;
        }
        boxes.forEach(item => { cursor += mysteryCard(item, margin, cursor, w - margin * 2) + MYSTERY_GAP; });
        footer(card, w, h, margin, "");
    }

    /** A pool with few rewards gets a shorter image rather than a page of empty space. */
    function poolHeight(pool) {
        const meters = (pool.pity ? 58 : 0) + (pool.limitedPity ? 58 : 0) + (pool.context ? 44 : 0);
        const needed = 344 + meters + 40 + pool.rewards.length * BAR_ROW + 78;
        return Math.max(POOL_MIN_HEIGHT, Math.min(POOL_MAX_HEIGHT, needed));
    }

    /**
     * The luck template shows overall luck when wholeAccount is set, and the selection otherwise.
     * The text comes from the app, so the image follows the interface language.
     */
    function draw(canvas, card, template, themeName, wholeAccount, wording) {
        words = wording ?? {};
        const [w, h] = template === "pool" ? [POOL_WIDTH, poolHeight(card.selected)]
            : template === "mystery" ? [POOL_WIDTH, mysteryHeight(card)] : SIZES[template];
        canvas.width = w;
        canvas.height = h;
        ctx = canvas.getContext("2d");
        theme = THEMES[themeName] ?? THEMES.sakura;
        if (template === "luck") drawLuck(card, wholeAccount ? null : card.selected, w, h);
        else if (template === "pool") drawPool(card, card.selected, w, h);
        else if (template === "mystery") drawMystery(card, w, h);
        else drawOverview(card, w, h);
    }

    /** The canvas as PNG bytes, as base64. */
    const png = canvas => canvas.toDataURL("image/png").split(",")[1];

    return { draw, png };
})();
