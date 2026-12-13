/**
 * Cloudflare Worker relay for ApparelFitBabel community authoring & tuning submissions (Schema v3 & v4).
 *
 * Supports:
 * - Schema v3: Leaf single-bodyType single-apparel `tuningOverrides`.
 * - Schema v4: Workbench-authored `races` (25-row numeric silhouettes), `pkgToRace` (1 package -> 1 race),
 *              `apparelOwner`, `garments` (kind, shoe cuts, legToBean pelvisEnd/hemArc), `skipDeform`,
 *              plus all 5 apparel-first step-by-step fallback tuning tiers:
 *                1. apparel[def].byTargetRace[race].bodyTypes[bt]
 *                2. apparel[def].byTargetRace[race].default
 *                3. apparel[def].default
 *                4. races[harRace].bodyTypes[bt]
 *                5. races[harRace].default
 */

const MAX_BODY_BYTES = 128 * 1024;
const COOLDOWN_SECONDS = 30;
const KEY_REGEX = /^[A-Za-z0-9_.\-]{1,120}$/;
const PKG_REGEX = /^[a-z0-9_.\-]{2,120}$/;
const VALID_KINDS = new Set(["shirt", "coat", "dress", "armor", "cape"]);

export default {
  async fetch(request, env, ctx) {
    const url = new URL(request.url);

    if (request.method === "OPTIONS") {
      return new Response(null, { status: 204, headers: corsHeaders() });
    }

    if (url.pathname === "/health" && request.method === "GET") {
      return jsonResp({ ok: true, service: "apparel-fit-babel-submit", schemas: [3, 4] }, 200);
    }

    if (url.pathname !== "/submit" || request.method !== "POST") {
      return jsonResp({ ok: false, error: "Not found" }, 404);
    }

    if (!env.GITHUB_TOKEN || !env.GITHUB_OWNER || !env.GITHUB_REPO) {
      return jsonResp({ ok: false, error: "Server not configured" }, 500);
    }

    const clientIp = request.headers.get("CF-Connecting-IP") || "unknown";
    const rateKey = new Request(`https://rate.internal/hacf/${encodeURIComponent(clientIp)}`);
    const cache = caches.default;
    const recent = await cache.match(rateKey);
    if (recent) {
      return jsonResp({ ok: false, error: `Rate limited. Please wait ${COOLDOWN_SECONDS}s between submissions.` }, 429);
    }

    const rawBody = await request.text();
    if (!rawBody || rawBody.length > MAX_BODY_BYTES) {
      return jsonResp({ ok: false, error: "Payload empty or exceeds 128 KB limit" }, 413);
    }

    let payload;
    try {
      payload = JSON.parse(rawBody);
    } catch {
      return jsonResp({ ok: false, error: "Invalid JSON body" }, 400);
    }

    const validationError = validatePayload(payload);
    if (validationError) {
      return jsonResp({ ok: false, error: validationError }, 400);
    }

    const submitter = sanitizeText(payload.submitter || "Anonymous", 60);
    const note = sanitizeText(payload.note || "", 400);
    const summary = sanitizeText(payload.summary || "Community Babel Submission", 120);
    const modVersion = sanitizeText(payload.modVersion || "1.7", 16);
    const entryCount = Number(payload.entryCount) || 1;
    const isV4 = payload.schemaVersion === 4;

    const patchBundle = isV4
      ? buildCleanV4Bundle(payload)
      : payload.tuningOverrides;
    const prettyJson = JSON.stringify(patchBundle, null, 2);

    const issueTitle = isV4 ? `[Babel Brick v4] ${summary}` : `[Babel Fit Tuning] ${summary}`;
    const issueBody = [
      `### Community Babel Submission (Schema v${payload.schemaVersion})`,
      `- **Submitter**: ${submitter}`,
      `- **Mod Version**: ${modVersion}`,
      `- **Item Count**: ${entryCount}`,
      note ? `- **Note**: ${note}` : null,
      ``,
      isV4 ? `### Babel Authoring & Tuning Bundle (Schema v4)` : `### tuning_overrides.json Patch`,
      "```json",
      prettyJson,
      "```",
      ``,
      `> Add the \`approved\` label to auto-merge into \`Common/CrossFitProfiles/\`.`
    ].filter((line) => line !== null).join("\n");

    const ghUrl = `https://api.github.com/repos/${env.GITHUB_OWNER}/${env.GITHUB_REPO}/issues`;
    const ghResp = await fetch(ghUrl, {
      method: "POST",
      headers: {
        "Authorization": `Bearer ${env.GITHUB_TOKEN}`,
        "Accept": "application/vnd.github+json",
        "User-Agent": "ApparelFitBabel-Worker/2.1",
        "X-GitHub-Api-Version": "2022-11-28",
        "Content-Type": "application/json"
      },
      body: JSON.stringify({
        title: issueTitle,
        body: issueBody,
        labels: ["community-tuning"]
      })
    });

    if (!ghResp.ok) {
      const ghErr = await ghResp.text();
      return jsonResp({ ok: false, error: `GitHub API error (${ghResp.status})`, detail: ghErr.slice(0, 200) }, 502);
    }

    const issue = await ghResp.json();

    ctx.waitUntil(
      cache.put(
        rateKey,
        new Response("1", { headers: { "Cache-Control": `public, max-age=${COOLDOWN_SECONDS}` } })
      )
    );

    return jsonResp({
      ok: true,
      issueNumber: issue.number,
      issueUrl: issue.html_url
    }, 201);
  }
};

function buildCleanV4Bundle(p) {
  const out = { schemaVersion: 4 };
  if (p.races && Object.keys(p.races).length > 0) out.races = p.races;
  if (p.pkgToRace && Object.keys(p.pkgToRace).length > 0) out.pkgToRace = p.pkgToRace;
  if (p.apparelOwner && Object.keys(p.apparelOwner).length > 0) out.apparelOwner = p.apparelOwner;
  if (p.garments && Object.keys(p.garments).length > 0) out.garments = p.garments;
  if (Array.isArray(p.skipDeform) && p.skipDeform.length > 0) out.skipDeform = p.skipDeform;
  if (p.tuningOverrides &&
      ((p.tuningOverrides.apparel && Object.keys(p.tuningOverrides.apparel).length > 0) ||
       (p.tuningOverrides.races && Object.keys(p.tuningOverrides.races).length > 0))) {
    out.tuningOverrides = p.tuningOverrides;
  }
  return out;
}

function validatePayload(p) {
  if (!p || typeof p !== "object") return "Payload must be an object";
  if (p.schemaVersion === 3) {
    return validateTuningOverrides(p.tuningOverrides, true, false);
  }
  if (p.schemaVersion !== 4) {
    return "Unsupported schemaVersion (expected 3 or 4)";
  }

  let brickCount = 0;

  if (p.races !== undefined) {
    if (!p.races || typeof p.races !== "object" || Array.isArray(p.races)) return "races must be an object";
    const entries = Object.entries(p.races);
    if (entries.length > 16) return "Too many race profiles in one submission (max 16)";
    for (const [rKey, rVal] of entries) {
      if (!KEY_REGEX.test(rKey) || rKey.toLowerCase() === "human") return `Invalid or protected race key: ${rKey}`;
      const err = validateRaceProfile(rKey, rVal);
      if (err) return err;
      brickCount++;
    }
  }

  if (p.pkgToRace !== undefined) {
    if (!p.pkgToRace || typeof p.pkgToRace !== "object" || Array.isArray(p.pkgToRace)) return "pkgToRace must be an object";
    const entries = Object.entries(p.pkgToRace);
    if (entries.length > 64) return "Too many pkgToRace bindings (max 64)";
    for (const [pkg, race] of entries) {
      if (!PKG_REGEX.test(pkg) || pkg.startsWith("ludeon.")) return `Invalid packageId: ${pkg}`;
      if (typeof race !== "string" || !KEY_REGEX.test(race)) return `Invalid target race for package ${pkg}`;
      brickCount++;
    }
  }

  if (p.apparelOwner !== undefined) {
    if (!p.apparelOwner || typeof p.apparelOwner !== "object" || Array.isArray(p.apparelOwner)) return "apparelOwner must be an object";
    const entries = Object.entries(p.apparelOwner);
    if (entries.length > 200) return "Too many apparelOwner mappings (max 200)";
    for (const [appDef, race] of entries) {
      if (!KEY_REGEX.test(appDef) || typeof race !== "string" || !KEY_REGEX.test(race)) return `Invalid apparelOwner ${appDef}`;
      brickCount++;
    }
  }

  if (p.garments !== undefined) {
    if (!p.garments || typeof p.garments !== "object" || Array.isArray(p.garments)) return "garments must be an object";
    const entries = Object.entries(p.garments);
    if (entries.length > 200) return "Too many garment entries (max 200)";
    for (const [gKey, gVal] of entries) {
      if (!KEY_REGEX.test(gKey)) return `Invalid garment defName: ${gKey}`;
      const err = validateGarment(gKey, gVal);
      if (err) return err;
      brickCount++;
    }
  }

  if (p.skipDeform !== undefined) {
    if (!Array.isArray(p.skipDeform) || p.skipDeform.length > 200) return "skipDeform must be an array (max 200)";
    for (const item of p.skipDeform) {
      if (typeof item !== "string" || !KEY_REGEX.test(item)) return `Invalid skipDeform defName: ${item}`;
      brickCount++;
    }
  }

  let hasTunings = false;
  if (p.tuningOverrides !== undefined) {
    const hasApparel = p.tuningOverrides?.apparel && Object.keys(p.tuningOverrides.apparel).length > 0;
    const hasRaces = p.tuningOverrides?.races && Object.keys(p.tuningOverrides.races).length > 0;
    if (hasApparel || hasRaces) {
      const tErr = validateTuningOverrides(p.tuningOverrides, true, true);
      if (tErr) return tErr;
      hasTunings = true;
    }
  }

  if (brickCount === 0 && !hasTunings) {
    return "Schema v4 submission contains neither authored profiles nor tuning rules";
  }
  return null;
}

function validateRaceProfile(key, rp) {
  if (!rp || typeof rp !== "object") return `Race profile must be an object (${key})`;
  if (rp.defName !== key) return `Race defName mismatch (${key})`;
  if (rp.packageId !== undefined && (typeof rp.packageId !== "string" || rp.packageId.length > 120)) return `Invalid packageId on ${key}`;
  if (rp.artShapeHash !== undefined && (typeof rp.artShapeHash !== "string" || !/^[0-9a-fA-F]{6,16}$/.test(rp.artShapeHash))) {
    return `Invalid artShapeHash on ${key}`;
  }
  if (!Array.isArray(rp.customDrawSize) || rp.customDrawSize.length !== 2 ||
      !isFiniteInRange(rp.customDrawSize[0], 0.25, 4.0) || !isFiniteInRange(rp.customDrawSize[1], 0.25, 4.0)) {
    return `Invalid customDrawSize on ${key}`;
  }
  if (!Array.isArray(rp.adultBodyTypes) || rp.adultBodyTypes.length < 1 || rp.adultBodyTypes.length > 12) {
    return `Invalid adultBodyTypes on ${key}`;
  }
  for (const bt of rp.adultBodyTypes) {
    if (typeof bt !== "string" || !KEY_REGEX.test(bt)) return `Invalid adultBodyType name on ${key}`;
  }
  if (!rp.profiles || typeof rp.profiles !== "object") return `Missing profiles on ${key}`;
  const profEntries = Object.entries(rp.profiles);
  if (profEntries.length < 1 || profEntries.length > 12) return `Invalid profiles count on ${key}`;
  for (const [bt, sil] of profEntries) {
    if (!KEY_REGEX.test(bt) || !sil || typeof sil !== "object") return `Invalid body profile ${key}/${bt}`;
    for (const dir of ["south", "east", "north"]) {
      const dErr = validateDirSil(sil[dir], `${key}/${bt}/${dir}`);
      if (dErr) return dErr;
    }
  }
  return null;
}

function validateDirSil(d, label) {
  if (!d || typeof d !== "object") return `Missing direction silhouette (${label})`;
  if (!isFiniteInRange(d.yTop, 0.0, 0.85) || !isFiniteInRange(d.yBot, 0.15, 1.0) || d.yBot <= d.yTop + 0.05) {
    return `Invalid yTop/yBot (${label})`;
  }
  if (!isFloatArray(d.cx, 25, 0.05, 0.95) || !isFloatArray(d.hw, 25, 0.005, 0.50)) {
    return `Invalid 25-row cx/hw arrays (${label})`;
  }
  if (d.yFoot !== undefined) {
    if (!isFiniteInRange(d.yFoot, d.yBot + 0.03, 1.0)) return `Invalid yFoot (${label})`;
    if (!isFloatArray(d.legCx, 9, 0.05, 0.95) || !isFloatArray(d.legHw, 9, 0.005, 0.50)) {
      return `Invalid 9-row legCx/legHw arrays (${label})`;
    }
  }
  return null;
}

function validateGarment(key, g) {
  if (!g || typeof g !== "object") return `Invalid garment object (${key})`;
  if (!VALID_KINDS.has(g.kind)) return `Invalid garment kind on ${key}`;
  if (g.sharedSource !== undefined && (typeof g.sharedSource !== "string" || !KEY_REGEX.test(g.sharedSource))) {
    return `Invalid sharedSource on ${key}`;
  }
  if (g.cuts !== undefined) {
    if (!g.cuts || typeof g.cuts !== "object") return `Invalid cuts on ${key}`;
    for (const [bt, arr] of Object.entries(g.cuts)) {
      if (!KEY_REGEX.test(bt) || !isFloatArray(arr, 3, 0.45, 0.999)) return `Invalid cuts[${bt}] on ${key}`;
    }
  }
  if (g.pelvisEnd !== undefined && !isFiniteInRange(g.pelvisEnd, 0.75, 1.05)) return `Invalid pelvisEnd on ${key}`;
  if (g.hemArc !== undefined && !isFiniteInRange(g.hemArc, 0.0, 0.05)) return `Invalid hemArc on ${key}`;
  return null;
}

function validateTuningOverrides(ov, requireNonEmpty, allowAllFiveTiers) {
  if (!ov || typeof ov !== "object") return "Missing tuningOverrides object";

  let ruleCount = 0;

  if (ov.races !== undefined) {
    if (!allowAllFiveTiers) {
      return "Schema v3 only accepts single-bodyType single-apparel rules; use Schema v4 for race fallback tiers";
    }
    if (!ov.races || typeof ov.races !== "object" || Array.isArray(ov.races)) return "tuningOverrides.races must be an object";
    for (const [raceKey, raceNode] of Object.entries(ov.races)) {
      if (!KEY_REGEX.test(raceKey) || raceKey.toLowerCase() === "human") {
        return `Invalid or protected race tuning key: ${raceKey}`;
      }
      const res = validateRaceTuningNode(raceNode, `races/${raceKey}`, true);
      if (typeof res === "string") return res;
      ruleCount += res;
    }
  }

  if (ov.apparel !== undefined) {
    if (!ov.apparel || typeof ov.apparel !== "object" || Array.isArray(ov.apparel)) return "tuningOverrides.apparel must be an object";
    for (const [appKey, appNode] of Object.entries(ov.apparel)) {
      if (!KEY_REGEX.test(appKey)) return `Invalid apparel key: ${appKey}`;
      if (!appNode || typeof appNode !== "object") return `Invalid apparel node: ${appKey}`;

      if (appNode.default !== undefined) {
        if (!allowAllFiveTiers) return `Unscoped apparel.default requires Schema v4 (${appKey})`;
        const dErr = validateTuningObj(appNode.default);
        if (dErr) return dErr;
        ruleCount++;
      }

      if (appNode.byTargetRace !== undefined) {
        if (!appNode.byTargetRace || typeof appNode.byTargetRace !== "object") return `Invalid byTargetRace for ${appKey}`;
        for (const [raceKey, raceNode] of Object.entries(appNode.byTargetRace)) {
          if (!KEY_REGEX.test(raceKey)) return `Invalid targetRace key: ${raceKey}`;
          const res = validateRaceTuningNode(raceNode, `${appKey}/${raceKey}`, allowAllFiveTiers);
          if (typeof res === "string") return res;
          ruleCount += res;
        }
      }
    }
  }

  if (requireNonEmpty && ruleCount === 0) return "No valid tuning rules found";
  return null;
}

function validateRaceTuningNode(node, pathLabel, allowDefault) {
  if (!node || typeof node !== "object") return `Race node must be an object (${pathLabel})`;
  let count = 0;

  if (node.default !== undefined) {
    if (!allowDefault) return `All-bodyTypes default requires Schema v4 (${pathLabel})`;
    const err = validateTuningObj(node.default);
    if (err) return err;
    count++;
  }

  if (node.bodyTypes !== undefined) {
    if (!node.bodyTypes || typeof node.bodyTypes !== "object") return `Invalid bodyTypes for ${pathLabel}`;
    for (const [btKey, btNode] of Object.entries(node.bodyTypes)) {
      if (!KEY_REGEX.test(btKey)) return `Invalid bodyType key: ${btKey}`;
      const err = validateTuningObj(btNode);
      if (err) return err;
      count++;
    }
  }

  if (count === 0) return `Empty race tuning node (${pathLabel})`;
  return count;
}

function validateTuningObj(t) {
  if (!t || typeof t !== "object") return "Tuning object invalid";
  const err = checkNums(t);
  if (err) return err;
  for (const dir of ["south", "east", "north"]) {
    if (t[dir] !== undefined) {
      const derr = checkNums(t[dir]);
      if (derr) return derr;
    }
  }
  return null;
}

function checkNums(o) {
  if (!o || typeof o !== "object") return "Direction tuning invalid";
  if (o.offsetX !== undefined && !isFiniteInRange(o.offsetX, -0.5, 0.5)) return "offsetX out of range [-0.5, 0.5]";
  if (o.offsetY !== undefined && !isFiniteInRange(o.offsetY, -0.5, 0.5)) return "offsetY out of range [-0.5, 0.5]";
  if (o.scaleX !== undefined && !isFiniteInRange(o.scaleX, 0.4, 2.0)) return "scaleX out of range [0.4, 2.0]";
  if (o.scaleY !== undefined && !isFiniteInRange(o.scaleY, 0.4, 2.0)) return "scaleY out of range [0.4, 2.0]";
  if (o.strength !== undefined && !isFiniteInRange(o.strength, 0.0, 1.0)) return "strength out of range [0, 1]";
  if (o.stiffness !== undefined && !isFiniteInRange(o.stiffness, 0.0, 1.0)) return "stiffness out of range [0, 1]";
  return null;
}

function isFiniteInRange(v, min, max) {
  return typeof v === "number" && Number.isFinite(v) && v >= min && v <= max;
}

function isFloatArray(arr, expectedLen, min, max) {
  if (!Array.isArray(arr) || arr.length !== expectedLen) return false;
  for (let i = 0; i < arr.length; i++) {
    if (!isFiniteInRange(arr[i], min, max)) return false;
  }
  return true;
}

function sanitizeText(str, maxLen) {
  return String(str).replace(/[\r\n`<>]/g, " ").trim().slice(0, maxLen);
}

function corsHeaders() {
  return {
    "Access-Control-Allow-Origin": "*",
    "Access-Control-Allow-Methods": "POST, GET, OPTIONS",
    "Access-Control-Allow-Headers": "Content-Type"
  };
}

function jsonResp(obj, status) {
  return new Response(JSON.stringify(obj), {
    status,
    headers: { "Content-Type": "application/json; charset=utf-8", ...corsHeaders() }
  });
}
