/**
 * Cloudflare Worker relay for UniversalApparelCrossFit community tuning submissions.
 *
 * Security & Hygiene:
 * - GitHub PAT lives ONLY in Cloudflare Worker Secrets (`wrangler secret put GITHUB_TOKEN`).
 * - Strict payload size cap (64 KB), JSON schema validation, numeric bounds clamping.
 * - Per-IP cooldown via Cloudflare Cache API to prevent spam without requiring KV.
 *
 * Required Worker Environment Variables:
 * - GITHUB_OWNER  (e.g. "your-github-username")
 * - GITHUB_REPO   (e.g. "UniversalApparelCrossFit")
 * Required Worker Secret:
 * - GITHUB_TOKEN  (Fine-grained PAT with Issues: Read & Write on that single repo only)
 */

const MAX_BODY_BYTES = 64 * 1024;
const COOLDOWN_SECONDS = 30;
const KEY_REGEX = /^[A-Za-z0-9_.\-]{1,120}$/;

export default {
  async fetch(request, env, ctx) {
    const url = new URL(request.url);

    if (request.method === "OPTIONS") {
      return new Response(null, { status: 204, headers: corsHeaders() });
    }

    if (url.pathname === "/health" && request.method === "GET") {
      return jsonResp({ ok: true, service: "universal-apparel-crossfit-submit" }, 200);
    }

    if (url.pathname !== "/submit" || request.method !== "POST") {
      return jsonResp({ ok: false, error: "Not found" }, 404);
    }

    if (!env.GITHUB_TOKEN || !env.GITHUB_OWNER || !env.GITHUB_REPO) {
      return jsonResp({ ok: false, error: "Server not configured" }, 500);
    }

    // Simple per-IP rate limit using Cloudflare Cache API
    const clientIp = request.headers.get("CF-Connecting-IP") || "unknown";
    const rateKey = new Request(`https://rate.internal/hacf/${encodeURIComponent(clientIp)}`);
    const cache = caches.default;
    const recent = await cache.match(rateKey);
    if (recent) {
      return jsonResp({ ok: false, error: `Rate limited. Please wait ${COOLDOWN_SECONDS}s between submissions.` }, 429);
    }

    const rawBody = await request.text();
    if (!rawBody || rawBody.length > MAX_BODY_BYTES) {
      return jsonResp({ ok: false, error: "Payload empty or exceeds 64 KB limit" }, 413);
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
    const summary = sanitizeText(payload.summary || "Community Tuning Patch", 120);
    const modVersion = sanitizeText(payload.modVersion || "1.7", 16);
    const entryCount = Number(payload.entryCount) || 1;
    const prettyJson = JSON.stringify(payload.tuningOverrides, null, 2);

    const issueTitle = `[CrossFit Tuning] ${summary}`;
    const issueBody = [
      `### Community Tuning Submission`,
      `- **Submitter**: ${submitter}`,
      `- **Mod Version**: ${modVersion}`,
      `- **Rule Count**: ${entryCount}`,
      note ? `- **Note**: ${note}` : null,
      ``,
      `### tuning_overrides.json Patch`,
      "```json",
      prettyJson,
      "```",
      ``,
      `> Add the \`approved\` label to auto-merge into \`Common/CrossFitProfiles/tuning_overrides.json\`.`
    ].filter((line) => line !== null).join("\n");

    const ghUrl = `https://api.github.com/repos/${env.GITHUB_OWNER}/${env.GITHUB_REPO}/issues`;
    const ghResp = await fetch(ghUrl, {
      method: "POST",
      headers: {
        "Authorization": `Bearer ${env.GITHUB_TOKEN}`,
        "Accept": "application/vnd.github+json",
        "User-Agent": "UniversalApparelCrossFit-Worker/1.0",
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

    // Record cooldown token in edge cache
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

function validatePayload(p) {
  if (!p || typeof p !== "object") return "Payload must be an object";
  if (p.schemaVersion !== 3) return "Unsupported schemaVersion (expected 3)";
  const ov = p.tuningOverrides;
  if (!ov || typeof ov !== "object") return "Missing tuningOverrides object";

  // Community uploads strictly accept single-bodyType single-apparel leaf rules only:
  // apparel[apparelDef].byTargetRace[targetRace].bodyTypes[bodyType]
  if (ov.races !== undefined) {
    return "Race-level overrides are not accepted; upload single-bodyType single-apparel rules only";
  }

  const hasApparel = ov.apparel && typeof ov.apparel === "object" && Object.keys(ov.apparel).length > 0;
  if (!hasApparel) return "tuningOverrides.apparel must contain at least one single-bodyType single-apparel rule";

  let leafCount = 0;
  for (const [appKey, appNode] of Object.entries(ov.apparel)) {
    if (!KEY_REGEX.test(appKey)) return `Invalid apparel key: ${appKey}`;
    if (!appNode || typeof appNode !== "object") return `Invalid apparel node: ${appKey}`;
    if (appNode.default !== undefined) {
      return `Unscoped apparel.default is not accepted (${appKey}); must specify byTargetRace and bodyTypes`;
    }
    if (!appNode.byTargetRace || typeof appNode.byTargetRace !== "object" || Object.keys(appNode.byTargetRace).length === 0) {
      return `Missing byTargetRace for apparel: ${appKey}`;
    }
    for (const [raceKey, raceNode] of Object.entries(appNode.byTargetRace)) {
      if (!KEY_REGEX.test(raceKey)) return `Invalid targetRace key: ${raceKey}`;
      const res = validateLeafRaceNode(raceNode, `${appKey}/${raceKey}`);
      if (typeof res === "string") return res;
      leafCount += res;
    }
  }

  if (leafCount === 0) return "No valid single-bodyType single-apparel rule found";
  return null;
}

function validateLeafRaceNode(node, pathLabel) {
  if (!node || typeof node !== "object") return `Race node must be an object (${pathLabel})`;
  if (node.default !== undefined) {
    return `All-bodyTypes default is not accepted (${pathLabel}); must specify a concrete bodyType`;
  }
  if (!node.bodyTypes || typeof node.bodyTypes !== "object" || Object.keys(node.bodyTypes).length === 0) {
    return `Missing concrete bodyTypes for ${pathLabel}`;
  }
  let count = 0;
  for (const [btKey, btNode] of Object.entries(node.bodyTypes)) {
    if (!KEY_REGEX.test(btKey)) return `Invalid bodyType key: ${btKey}`;
    const err = validateTuningObj(btNode);
    if (err) return err;
    count++;
  }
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
  if (o.offsetX !== undefined && (!isFiniteNum(o.offsetX) || o.offsetX < -0.5 || o.offsetX > 0.5)) return "offsetX out of range [-0.5, 0.5]";
  if (o.offsetY !== undefined && (!isFiniteNum(o.offsetY) || o.offsetY < -0.5 || o.offsetY > 0.5)) return "offsetY out of range [-0.5, 0.5]";
  if (o.scaleX !== undefined && (!isFiniteNum(o.scaleX) || o.scaleX < 0.4 || o.scaleX > 2.0)) return "scaleX out of range [0.4, 2.0]";
  if (o.scaleY !== undefined && (!isFiniteNum(o.scaleY) || o.scaleY < 0.4 || o.scaleY > 2.0)) return "scaleY out of range [0.4, 2.0]";
  if (o.strength !== undefined && (!isFiniteNum(o.strength) || o.strength < 0 || o.strength > 1)) return "strength out of range [0, 1]";
  if (o.stiffness !== undefined && (!isFiniteNum(o.stiffness) || o.stiffness < 0 || o.stiffness > 1)) return "stiffness out of range [0, 1]";
  return null;
}

function isFiniteNum(v) {
  return typeof v === "number" && Number.isFinite(v);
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
