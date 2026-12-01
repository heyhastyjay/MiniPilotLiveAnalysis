// Public read-only snapshot for https://minipilot.jayhasty.com
// The path prefixes stay so the previous jayhasty.com/minipilotlive URL keeps working.
// The lab computer POSTs the latest trend and calculations. This process stores
// that snapshot and serves the dashboard page.
const http = require("http");
const fs = require("fs");
const path = require("path");
const crypto = require("crypto");

const PORT = Number(process.env.PORT || 8787);
const LIVE = process.env.LIVE_DIR || __dirname;
const SNAPSHOT_PATH = process.env.SNAPSHOT_PATH || path.join(LIVE, "snapshot.json");
const TOKEN = process.env.MINIPILOT_INGEST_TOKEN || "";
const MAX_BODY = 48 * 1024 * 1024;
const PREFIXES = ["/minipilotlive", "/SBU-IGIT-minipilot"];

const FILES = {
  "/": { file: "index.html", type: "text/html; charset=utf-8" },
  "/index.html": { file: "index.html", type: "text/html; charset=utf-8" },
  "/igit.png": { file: "igit.png", type: "image/png" },
  "/specview-stirred.png": { file: "specview-stirred.png", type: "image/png" },
  "/specview-packed.png": { file: "specview-packed.png", type: "image/png" }
};

const NOTES_MAX = 100000;
let snapshot = {
  connected: false,
  receivedAt: null,
  trend: null,
  points: [],
  vars: null,
  notes: "",
  notesAt: ""
};

function loadSnapshot() {
  try {
    const text = fs.readFileSync(SNAPSHOT_PATH, "utf8");
    const doc = JSON.parse(text);
    if (doc && typeof doc === "object") snapshot = doc;
  } catch (err) {
    if (err.code !== "ENOENT") console.error("snapshot read:", err.message);
  }
}

function saveSnapshot() {
  const dir = path.dirname(SNAPSHOT_PATH);
  fs.mkdirSync(dir, { recursive: true });
  const tmp = SNAPSHOT_PATH + ".tmp";
  fs.writeFileSync(tmp, JSON.stringify(snapshot));
  fs.renameSync(tmp, SNAPSHOT_PATH);
}

function sameToken(got) {
  if (!TOKEN || !got) return false;
  const a = Buffer.from(TOKEN);
  const b = Buffer.from(got);
  if (a.length !== b.length) return false;
  return crypto.timingSafeEqual(a, b);
}

function routeOf(urlPath) {
  const bare = urlPath.split("?")[0];
  for (const prefix of PREFIXES) {
    if (bare === prefix || bare.startsWith(prefix + "/")) {
      return bare.slice(prefix.length) || "/";
    }
  }
  return bare;
}

function send(res, status, body, type) {
  const buf = Buffer.isBuffer(body) ? body : Buffer.from(body);
  res.writeHead(status, {
    "Content-Type": type,
    "Content-Length": buf.length,
    "Cache-Control": "no-store",
    "Access-Control-Allow-Origin": "*",
    "Access-Control-Allow-Headers": "Content-Type, Authorization",
    "Access-Control-Allow-Methods": "GET, POST, OPTIONS"
  });
  res.end(buf);
}

function sendJson(res, status, obj) {
  send(res, status, JSON.stringify(obj), "application/json; charset=utf-8");
}

function applyIngest(body) {
  const keepTrend = snapshot ? snapshot.trend : null;
  const keepPoints = snapshot && Array.isArray(snapshot.points) ? snapshot.points : [];
  const keepVars = snapshot ? snapshot.vars : null;
  let notes = snapshot && typeof snapshot.notes === "string" ? snapshot.notes : "";
  let notesAt = snapshot && typeof snapshot.notesAt === "string" ? snapshot.notesAt : "";
  if (typeof body.notes === "string" && typeof body.notesAt === "string" && body.notesAt) {
    if (!notesAt || body.notesAt >= notesAt) {
      notes = body.notes.slice(0, NOTES_MAX);
      notesAt = body.notesAt;
    }
  }
  const disconnect = body.connected === false && body.trend == null;
  snapshot = {
    connected: disconnect ? false : body.connected !== false,
    receivedAt: new Date().toISOString(),
    trend: body.trend != null ? body.trend : keepTrend,
    points: Array.isArray(body.points) ? body.points : keepPoints,
    vars: body.vars !== undefined ? body.vars : keepVars,
    notes: notes,
    notesAt: notesAt
  };
  saveSnapshot();
}

function snapshotMeta() {
  const trend = snapshot && snapshot.trend && typeof snapshot.trend === "object" && !Array.isArray(snapshot.trend) ? snapshot.trend : {};
  const points = snapshot && Array.isArray(snapshot.points) ? snapshot.points : [];
  let mix = points.length;
  for (let i = 0; i < points.length; i++) {
    const p = points[i] || {};
    const when = String(p.when || p.file || "");
    mix = (mix + when.length + Math.round(Number(p.x) * 1000 || 0) + Math.round(Number(p.cin) * 10 || 0)) | 0;
  }
  return {
    connected: !!(snapshot && snapshot.connected),
    receivedAt: snapshot ? snapshot.receivedAt : null,
    notesAt: snapshot && snapshot.notesAt ? snapshot.notesAt : "",
    updated: trend.updated || "",
    samples: trend.samples || 0,
    points: points.length + ":" + mix,
    vars: snapshot && snapshot.vars ? JSON.stringify(snapshot.vars) : ""
  };
}

function readBody(req) {
  return new Promise((resolve, reject) => {
    const chunks = [];
    let size = 0;
    req.on("data", (chunk) => {
      size += chunk.length;
      if (size > MAX_BODY) {
        reject(Object.assign(new Error("body too large"), { status: 413 }));
        req.destroy();
        return;
      }
      chunks.push(chunk);
    });
    req.on("end", () => resolve(Buffer.concat(chunks).toString("utf8")));
    req.on("error", reject);
  });
}

loadSnapshot();

const server = http.createServer(async (req, res) => {
  try {
    if (req.method === "OPTIONS") {
      send(res, 204, "", "text/plain");
      return;
    }
    const route = routeOf(req.url || "/");
    if (req.method === "GET" && route === "/api/snapshot") {
      const q = (req.url || "").split("?")[1] || "";
      if (/(^|&)meta=1(&|$)/.test(q)) {
        sendJson(res, 200, snapshotMeta());
        return;
      }
      sendJson(res, 200, snapshot);
      return;
    }
    if (req.method === "POST" && route === "/api/ingest") {
      if (!TOKEN) {
        sendJson(res, 503, { error: "ingest token is not configured" });
        return;
      }
      const header = String(req.headers.authorization || "");
      const got = header.startsWith("Bearer ") ? header.slice(7).trim() : "";
      if (!sameToken(got)) {
        sendJson(res, 401, { error: "unauthorized" });
        return;
      }
      let body;
      try {
        body = JSON.parse(await readBody(req));
      } catch (err) {
        sendJson(res, err.status || 400, { error: "invalid json" });
        return;
      }
      if (!body || typeof body !== "object" || Array.isArray(body)) {
        sendJson(res, 400, { error: "expected an object" });
        return;
      }
      if (body.trend != null && (typeof body.trend !== "object" || Array.isArray(body.trend))) {
        sendJson(res, 400, { error: "trend must be an object" });
        return;
      }
      if (body.points != null && !Array.isArray(body.points)) {
        sendJson(res, 400, { error: "points must be an array" });
        return;
      }
      applyIngest(body);
      sendJson(res, 200, { ok: true, receivedAt: snapshot.receivedAt });
      return;
    }
    if (req.method === "POST" && route === "/api/notes") {
      let body;
      try {
        body = JSON.parse(await readBody(req));
      } catch (err) {
        sendJson(res, err.status || 400, { error: "invalid json" });
        return;
      }
      if (!body || typeof body.notes !== "string") {
        sendJson(res, 400, { error: "notes must be text" });
        return;
      }
      if (body.notes.length > NOTES_MAX) {
        sendJson(res, 400, { error: "Lab notes are too long" });
        return;
      }
      snapshot.notes = body.notes;
      snapshot.notesAt = new Date().toISOString();
      snapshot.receivedAt = snapshot.notesAt;
      saveSnapshot();
      sendJson(res, 200, { ok: true, notesAt: snapshot.notesAt });
      return;
    }
    if (req.method === "GET" && FILES[route]) {
      const spec = FILES[route];
      const file = path.join(LIVE, spec.file);
      const bytes = fs.readFileSync(file);
      send(res, 200, bytes, spec.type);
      return;
    }
    sendJson(res, 404, { error: "not found" });
  } catch (err) {
    console.error(err);
    try { sendJson(res, 500, { error: "server error" }); } catch (e) { /* closed */ }
  }
});

server.listen(PORT, "0.0.0.0", () => {
  console.log("minipilot public http://0.0.0.0:" + PORT + PREFIXES[0]);
});
