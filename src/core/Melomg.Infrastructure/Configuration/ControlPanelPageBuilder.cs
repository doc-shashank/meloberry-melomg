using System.Net;
using System.Text.Json;
using Melomg.Domain.Kernel;

namespace Melomg.Infrastructure.Configuration;

/// <summary>
/// Generates the self-contained single-file HTML/CSS/JS Control Panel served by <c>melomg config ui</c>.
/// Zero external CDN dependencies, CSRF-protected API calls, 4 themes (Berry/Light/Dark/Paper),
/// live polygon/obfuscation canvas preview, model slot management, runtime installer, and cache controls.
/// </summary>
internal static class ControlPanelPageBuilder
{
    public static string BuildHtml(string csrfToken)
    {
        string version = WebUtility.HtmlEncode(MelomgVersion.Current);
        string encodedCsrf = $"\"{JsonEncodedText.Encode(csrfToken ?? string.Empty)}\"";

        return $$"""
<!DOCTYPE html>
<html lang="en" data-theme="berry">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1.0" />
  <link rel="icon" href="data:," />
  <title>melomg Control Panel — v{{version}}</title>
  <style>
    :root, [data-theme="berry"] {
      --bg: #fdf6f9; --surface: #ffffff; --surface-2: #f9eef3; --border: #ecd7e0;
      --text: #1f1722; --muted: #6c5b70; --accent: #b8295b; --accent-hover: #9f204d;
      --accent-soft: #fce8ef; --ok: #198754; --warn: #d97706; --bad: #dc3545;
    }
    [data-theme="light"] {
      --bg: #f6f8fa; --surface: #ffffff; --surface-2: #eef2f6; --border: #e2e8f0;
      --text: #0f172a; --muted: #475569; --accent: #2563eb; --accent-hover: #1d4ed8;
      --accent-soft: #dbeafe; --ok: #198754; --warn: #d97706; --bad: #dc3545;
    }
    [data-theme="dark"] {
      --bg: #0f1117; --surface: #181b24; --surface-2: #202431; --border: #2a2f3d;
      --text: #f1f5f9; --muted: #94a3b8; --accent: #f43f5e; --accent-hover: #e11d48;
      --accent-soft: #311520; --ok: #198754; --warn: #d97706; --bad: #dc3545;
    }
    [data-theme="paper"] {
      --bg: #f7f3e9; --surface: #fffdf8; --surface-2: #efe9dc; --border: #e7dcc8;
      --text: #2c241b; --muted: #6f6254; --accent: #9a3412; --accent-hover: #7c2d12;
      --accent-soft: #ffedd5; --ok: #198754; --warn: #d97706; --bad: #dc3545;
    }
    * { box-sizing: border-box; }
    html, body { margin: 0; height: 100%; font-family: system-ui, -apple-system, Segoe UI, Roboto, sans-serif; background: var(--bg); color: var(--text); }
    .shell { display: flex; flex-direction: column; min-height: 100vh; }
    .topbar { display: flex; align-items: center; justify-content: space-between; gap: 12px; flex-wrap: wrap; padding: 12px 20px; background: var(--surface); border-bottom: 1px solid var(--border); position: sticky; top: 0; z-index: 20; }
    .brand { display: flex; align-items: center; gap: 10px; }
    .brand h1 { margin: 0; font-size: 16px; font-weight: 800; color: var(--accent); letter-spacing: -0.02em; }
    .pill { display: inline-flex; align-items: center; padding: 3px 9px; border-radius: 999px; font-size: 11px; font-weight: 700; border: 1px solid var(--border); background: var(--surface-2); color: var(--muted); }
    .pill.ok { color: var(--ok); border-color: var(--ok); }
    .pill.warn { color: var(--warn); border-color: var(--warn); }
    .pill.dirty { color: var(--accent); border-color: var(--accent); background: var(--accent-soft); }
    .controls { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
    .seg { display: inline-flex; border: 1px solid var(--border); border-radius: 8px; overflow: hidden; background: var(--bg); }
    .seg button { border: none; background: transparent; color: var(--muted); padding: 5px 10px; font-size: 12px; font-weight: 600; cursor: pointer; }
    .seg button.active { background: var(--accent); color: #fff; }
    .btn { padding: 7px 13px; border-radius: 8px; border: 1px solid var(--border); background: var(--surface-2); color: var(--text); font-size: 12.5px; font-weight: 700; cursor: pointer; }
    .btn:hover { border-color: var(--accent); color: var(--accent); }
    .btn.primary { background: var(--accent); border-color: var(--accent); color: #fff; }
    .btn.primary:hover { background: var(--accent-hover); color: #fff; }
    .btn.danger { border-color: var(--bad); color: var(--bad); }
    .btn:disabled { opacity: 0.5; cursor: not-allowed; }
    .main { display: grid; grid-template-columns: 220px minmax(0, 1fr); gap: 18px; max-width: 1180px; width: 100%; margin: 20px auto; padding: 0 20px 40px; }
    @media (max-width: 760px) { .main { grid-template-columns: 1fr; } }
    .nav { display: flex; flex-direction: column; gap: 6px; }
    .nav button { text-align: left; padding: 10px 12px; border-radius: 10px; border: 1px solid transparent; background: transparent; color: var(--muted); font-size: 13px; font-weight: 700; cursor: pointer; }
    .nav button:hover { background: var(--surface); color: var(--text); border-color: var(--border); }
    .nav button.active { background: var(--accent-soft); color: var(--accent); border-color: var(--accent); }
    .panel { display: none; flex-direction: column; gap: 16px; }
    .panel.active { display: flex; }
    .card { background: var(--surface); border: 1px solid var(--border); border-radius: 14px; padding: 18px; display: flex; flex-direction: column; gap: 14px; }
    .card h2 { margin: 0; font-size: 15px; font-weight: 800; }
    .card p.sub { margin: -8px 0 0; font-size: 12.5px; color: var(--muted); }
    .grid-2 { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 14px; }
    @media (max-width: 640px) { .grid-2 { grid-template-columns: 1fr; } }
    .field { display: flex; flex-direction: column; gap: 6px; }
    .field label { font-size: 12px; font-weight: 700; color: var(--muted); display: flex; justify-content: space-between; }
    .field input[type="text"], .field input[type="number"], .field select {
      padding: 8px 10px; border-radius: 8px; border: 1px solid var(--border); background: var(--bg); color: var(--text); font-size: 13px;
    }
    .field input[type="range"] { width: 100%; accent-color: var(--accent); }
    .toggle-row { display: flex; align-items: center; justify-content: space-between; padding: 8px 12px; border-radius: 10px; background: var(--surface-2); border: 1px solid var(--border); font-size: 13px; font-weight: 600; }
    .toggle-row input { width: 17px; height: 17px; accent-color: var(--accent); cursor: pointer; }
    .kv-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(180px, 1fr)); gap: 10px; }
    .kv { background: var(--surface-2); border: 1px solid var(--border); border-radius: 10px; padding: 10px 12px; }
    .kv .k { font-size: 11px; text-transform: uppercase; letter-spacing: 0.04em; color: var(--muted); font-weight: 700; }
    .kv .v { font-size: 13.5px; font-weight: 700; margin-top: 3px; word-break: break-all; }
    .slot-list { display: flex; flex-direction: column; gap: 10px; }
    .slot-row { display: flex; align-items: center; justify-content: space-between; gap: 10px; flex-wrap: wrap; padding: 10px 12px; border-radius: 10px; background: var(--surface-2); border: 1px solid var(--border); font-size: 12.5px; }
    .canvas-wrap { display: flex; align-items: center; justify-content: center; background: var(--bg); border: 1px solid var(--border); border-radius: 12px; padding: 14px; }
    #maskPreview { border-radius: 8px; max-width: 100%; height: auto; }
    .toast { position: fixed; right: 20px; bottom: 20px; padding: 10px 16px; border-radius: 10px; background: var(--surface); border: 1px solid var(--accent); color: var(--text); font-size: 13px; font-weight: 700; box-shadow: 0 12px 32px rgba(0,0,0,0.35); opacity: 0; transform: translateY(10px); transition: all 180ms ease; pointer-events: none; z-index: 50; }
    .toast.show { opacity: 1; transform: translateY(0); }
    .toast.err { border-color: var(--bad); color: var(--bad); }
  </style>
</head>
<body>
<div class="shell">
  <header class="topbar">
    <div class="brand">
      <h1>melomg Control Panel</h1>
      <span class="pill" id="verPill">v{{version}}</span>
      <span class="pill" id="enginePill">loading...</span>
      <span class="pill dirty" id="dirtyPill" style="display:none;">Unsaved changes</span>
    </div>
    <div class="controls">
      <div class="seg" id="themeSeg">
        <button type="button" data-theme-val="berry" class="active">Berry</button>
        <button type="button" data-theme-val="light">Light</button>
        <button type="button" data-theme-val="dark">Dark</button>
        <button type="button" data-theme-val="paper">Paper</button>
      </div>
      <button type="button" class="btn" id="btnResetDefaults">Reset Defaults</button>
      <button type="button" class="btn primary" id="btnSaveDefaults">Save Defaults</button>
    </div>
  </header>

  <div class="main">
    <nav class="nav" id="tabNav">
      <button type="button" class="active" data-tab="models">Models &amp; Thresholds</button>
      <button type="button" data-tab="runtime">Runtime &amp; Cache</button>
      <button type="button" data-tab="extraction">Extraction &amp; Boundaries</button>
      <button type="button" data-tab="masking">Obfuscation &amp; Polygons</button>
      <button type="button" data-tab="text">Text Extraction</button>
    </nav>

    <main>
      <section class="panel active" id="tab-models">
        <div class="card">
          <h2>Active Layout Model &amp; Thresholds</h2>
          <p class="sub">Configure DocLayout-YOLO or custom ONNX models for layout, segmentation (MobileSAM), and bitmap text detection (PP-OCRv5/DBNet).</p>
          <div class="kv-grid" id="modelSummary"></div>
          <div class="grid-2">
            <div class="field">
              <label>Confidence Threshold <span id="confVal">0.35</span></label>
              <input type="range" id="confSlider" min="0.05" max="0.99" step="0.01" value="0.35" />
            </div>
            <div class="field">
              <label>IoU Threshold <span id="iouVal">0.45</span></label>
              <input type="range" id="iouSlider" min="0.10" max="0.95" step="0.01" value="0.45" />
            </div>
          </div>
          <div class="controls">
            <button type="button" class="btn primary" id="btnSaveThresholds">Apply Thresholds</button>
            <button type="button" class="btn" id="btnResetModel">Reset Layout Model</button>
          </div>
        </div>
        <div class="card">
          <h2>Register Model Slot (ONNX)</h2>
          <div class="grid-2">
            <div class="field">
              <label>Model Role</label>
              <select id="slotRole">
                <option value="layout">layout (Figure/Diagram/Chart)</option>
                <option value="segmentation">segmentation (Tier-2 Contour Mask)</option>
                <option value="text-det">text-det (Tier-2 Bitmap Text Labels)</option>
              </select>
            </div>
            <div class="field">
              <label>Local .onnx File Path</label>
              <input type="text" id="slotPath" placeholder="C:\path\to\model.onnx" />
            </div>
          </div>
          <div class="controls">
            <button type="button" class="btn primary" id="btnSetModelSlot">Validate &amp; Register Slot</button>
          </div>
          <div class="slot-list" id="slotList"></div>
        </div>
      </section>

      <section class="panel" id="tab-runtime">
        <div class="card">
          <h2>ONNX Runtime &amp; Provider</h2>
          <div class="kv-grid" id="runtimeSummary"></div>
          <div class="grid-2">
            <div class="field">
              <label>Default Execution Provider</label>
              <select id="defProvider">
                <option value="directml">DirectML (GPU)</option>
                <option value="cpu">CPU</option>
              </select>
            </div>
            <div class="field">
              <label>Auto-Provisioning</label>
              <div class="toggle-row"><span>Auto-install runtime when missing</span><input type="checkbox" id="defAutoInstall" /></div>
            </div>
          </div>
          <div class="toggle-row"><span>Offline mode by default (skip network checks)</span><input type="checkbox" id="defOffline" /></div>
          <div class="controls">
            <button type="button" class="btn primary" id="btnInstallRuntime">Install / Repair Runtime + Model</button>
            <button type="button" class="btn danger" id="btnUninstallRuntime">Uninstall Runtime</button>
          </div>
        </div>
        <div class="card">
          <h2>Document Cache</h2>
          <div class="kv-grid" id="cacheSummary"></div>
          <div class="controls">
            <button type="button" class="btn danger" id="btnClearCache">Clear Document Cache</button>
          </div>
        </div>
      </section>

      <section class="panel" id="tab-extraction">
        <div class="card">
          <h2>Figure Extraction &amp; Exact Pixel Boundaries</h2>
          <div class="grid-2">
            <div class="field">
              <label>Output Format</label>
              <select id="defFormat"><option value="png">PNG (lossless)</option><option value="jpg">JPEG</option></select>
            </div>
            <div class="field">
              <label>Quality Preset or 1-100</label>
              <input type="text" id="defQuality" value="90" />
            </div>
            <div class="field">
              <label>DPI (72–600) <span id="dpiVal">150</span></label>
              <input type="range" id="defDpi" min="72" max="600" step="6" value="150" />
            </div>
            <div class="field">
              <label>Padding (px, 0–100) <span id="padVal">8</span></label>
              <input type="range" id="defPadding" min="0" max="100" step="1" value="8" />
            </div>
            <div class="field">
              <label>Table Output Format</label>
              <select id="defTableFormat">
                <option value="image">Image crop</option>
                <option value="markdown">Markdown (.md)</option>
                <option value="both">Both (Image + Markdown)</option>
              </select>
            </div>
            <div class="field">
              <label>Label Mask Padding (px, 0–20) <span id="maskPadVal">1</span></label>
              <input type="range" id="defMaskPadding" min="0" max="20" step="1" value="1" />
            </div>
          </div>
          <div class="grid-2">
            <div class="toggle-row"><span>Include caption in crop</span><input type="checkbox" id="defIncludeCaption" /></div>
            <div class="toggle-row"><span>Emit .meta.json sidecar</span><input type="checkbox" id="defIncludeMeta" /></div>
            <div class="toggle-row"><span>Emit .coords.json sidecar (--coords)</span><input type="checkbox" id="defEmitCoords" /></div>
            <div class="toggle-row"><span>Emit manifest.json</span><input type="checkbox" id="defEmitManifest" /></div>
            <div class="toggle-row"><span>Exact pixel tight bounds (--tight-bounds)</span><input type="checkbox" id="defTightBounds" /></div>
            <div class="toggle-row"><span>Extract silhouette contour (--contour)</span><input type="checkbox" id="defExtractContour" /></div>
            <div class="toggle-row"><span>Split multi-panel figures (--split-panels)</span><input type="checkbox" id="defSplitPanels" /></div>
            <div class="toggle-row"><span>Export raw vector/chemical SVG (--preserve-vectors)</span><input type="checkbox" id="defPreserveVectors" /></div>
            <div class="toggle-row"><span>Pixel-tight ink snapping on label masks (--tight-label-masks)</span><input type="checkbox" id="defTightLabelMasks" /></div>
          </div>
        </div>
      </section>

      <section class="panel" id="tab-masking">
        <div class="card">
          <h2>Label Obfuscation &amp; Polygon Masking</h2>
          <div class="grid-2">
            <div class="field">
              <label>Obfuscation Style</label>
              <select id="defMaskStyle">
                <option value="solid">Solid Fill</option>
                <option value="blur">3-Pass Blur</option>
                <option value="pixelate">Pixelate / Mosaic</option>
                <option value="whiteout">Adaptive Whiteout</option>
              </select>
            </div>
            <div class="field">
              <label>Solid Fill Color (#RRGGBB)</label>
              <input type="text" id="defMaskColor" value="#1E293B" />
            </div>
            <div class="field">
              <label>Default Mask Output Mode</label>
              <select id="defMaskMode">
                <option value="apply">Apply (bake masks onto PNG/JPG)</option>
                <option value="metadata-only">Metadata-only (unmasked PNG + normalized coords)</option>
              </select>
            </div>
            <div class="field">
              <label>Rotated Labels</label>
              <div class="toggle-row"><span>Prefer polygon masks for angled text</span><input type="checkbox" id="defPreferPolygon" /></div>
            </div>
          </div>
          <div class="canvas-wrap">
            <canvas id="maskPreview" width="520" height="160"></canvas>
          </div>
        </div>
      </section>

      <section class="panel" id="tab-text">
        <div class="card">
          <h2>Heading &amp; Paragraph Text Extraction Defaults</h2>
          <div class="grid-2">
            <div class="field">
              <label>Default Text Format</label>
              <select id="defTextFormat">
                <option value="markdown">Markdown (H1–H4 + paragraphs)</option>
                <option value="json">Structured JSON blocks</option>
              </select>
            </div>
          </div>
          <div class="grid-2">
            <div class="toggle-row"><span>Exclude running headers &amp; footers</span><input type="checkbox" id="defExcludeHf" /></div>
            <div class="toggle-row"><span>Repair line-end hyphenation</span><input type="checkbox" id="defDeHyphenate" /></div>
            <div class="toggle-row"><span>Normalize Unicode ligatures (fi/fl/ff)</span><input type="checkbox" id="defNormLig" /></div>
          </div>
        </div>
      </section>
    </main>
  </div>
</div>
<div class="toast" id="toast"></div>
<script>
(() => {
  const CSRF = {{encodedCsrf}};
  const $ = id => document.getElementById(id);
  const VALID_THEMES = new Set(["berry", "light", "dark", "paper"]);
  let dirty = false;

  function applyTheme(theme) {
    const next = VALID_THEMES.has(theme) ? theme : "berry";
    document.documentElement.dataset.theme = next;
    $("themeSeg")?.querySelectorAll("button").forEach(b => {
      b.classList.toggle("active", b.dataset.themeVal === next);
    });
    if ($("maskPreview")) drawMaskPreview();
  }

  (() => {
    const params = new URLSearchParams(window.location.search);
    const initialTheme = (params.get("theme") || "").trim().toLowerCase();
    if (VALID_THEMES.has(initialTheme)) {
      applyTheme(initialTheme);
    }
    const isGuiEmbedded = params.get("gui") === "1" || params.get("embedded") === "1" || window.self !== window.top;
    if (isGuiEmbedded && $("themeSeg")) {
      $("themeSeg").style.display = "none";
    }
  })();

  window.addEventListener("message", (ev) => {
    const msg = ev.data;
    if (msg && typeof msg === "object" && msg.type === "mby-host-theme" && typeof msg.theme === "string") {
      applyTheme(msg.theme.trim().toLowerCase());
    }
  });

  function toast(msg, isErr) {
    const el = $("toast");
    el.textContent = msg;
    el.className = "toast show" + (isErr ? " err" : "");
    clearTimeout(el._t);
    el._t = setTimeout(() => el.classList.remove("show"), 2800);
  }

  function setDirty(v) {
    dirty = v;
    $("dirtyPill").style.display = v ? "inline-flex" : "none";
  }

  async function api(path, method = "GET", body = null) {
    const headers = { "Accept": "application/json" };
    if (method !== "GET") {
      headers["Content-Type"] = "application/json";
      headers["X-Melomg-Csrf"] = CSRF;
    }
    const res = await fetch(path, { method, headers, body: body ? JSON.stringify(body) : null });
    const data = await res.json().catch(() => ({}));
    if (!res.ok) throw new Error(data.error || `HTTP ${res.status}`);
    return data;
  }

  function drawMaskPreview() {
    const c = $("maskPreview");
    const ctx = c.getContext("2d");
    ctx.fillStyle = "#f8fafc";
    ctx.fillRect(0, 0, c.width, c.height);
    ctx.strokeStyle = "#cbd5e1";
    ctx.lineWidth = 1.5;
    ctx.beginPath(); ctx.arc(130, 80, 48, 0, Math.PI * 2); ctx.stroke();
    ctx.beginPath(); ctx.moveTo(178, 80); ctx.lineTo(250, 56); ctx.stroke();
    ctx.beginPath(); ctx.moveTo(170, 108); ctx.lineTo(260, 122); ctx.stroke();

    const style = $("defMaskStyle").value;
    const color = /^#[0-9a-fA-F]{6}$/.test($("defMaskColor").value.trim()) ? $("defMaskColor").value.trim() : "#1E293B";
    const metaOnly = $("defMaskMode").value === "metadata-only";

    function drawLabelBox(x, y, w, h, angle, text) {
      ctx.save();
      ctx.translate(x, y);
      ctx.rotate(angle);
      ctx.fillStyle = "#0f172a";
      ctx.font = "bold 14px system-ui";
      ctx.fillText(text, 8, 19);
      if (metaOnly) {
        const accentColor = getComputedStyle(document.documentElement).getPropertyValue("--accent").trim() || "#b8295b";
        ctx.strokeStyle = accentColor;
        ctx.setLineDash([4, 3]);
        ctx.lineWidth = 2;
        ctx.strokeRect(0, 0, w, h);
      } else if (style === "solid") {
        ctx.fillStyle = color;
        ctx.fillRect(0, 0, w, h);
      } else if (style === "whiteout") {
        ctx.fillStyle = "#f8fafc";
        ctx.fillRect(0, 0, w, h);
        ctx.strokeStyle = "#94a3b8";
        ctx.setLineDash([2, 2]);
        ctx.strokeRect(0, 0, w, h);
      } else if (style === "pixelate") {
        for (let py = 0; py < h; py += 6) {
          for (let px = 0; px < w; px += 6) {
            ctx.fillStyle = ((px + py) / 6) % 2 === 0 ? "#64748b" : "#94a3b8";
            ctx.fillRect(px, py, 6, 6);
          }
        }
      } else {
        ctx.fillStyle = "rgba(100,116,139,0.55)";
        ctx.fillRect(0, 0, w, h);
      }
      ctx.restore();
    }

    drawLabelBox(256, 40, 145, 28, 0, "Glomerulus");
    drawLabelBox(266, 98, 175, 28, -0.18, "Bowman capsule");
  }

  function renderState(s) {
    $("verPill").textContent = "v" + s.version;
    const ep = $("enginePill");
    ep.textContent = s.runtime.activeInferenceEngine || "managed-fallback";
    ep.className = "pill " + (s.runtime.isInstalled && s.runtime.pretrainedModelInstalled ? "ok" : "warn");

    const d = s.defaults;
    $("defFormat").value = d.format;
    $("defQuality").value = d.quality;
    $("defDpi").value = d.dpi; $("dpiVal").textContent = d.dpi;
    $("defPadding").value = d.paddingPx; $("padVal").textContent = d.paddingPx;
    $("defTableFormat").value = d.tableFormat || "image";
    $("defMaskPadding").value = d.maskPaddingPx ?? 1; $("maskPadVal").textContent = d.maskPaddingPx ?? 1;
    $("defIncludeCaption").checked = d.includeCaption;
    $("defIncludeMeta").checked = d.includeMetadata;
    $("defEmitCoords").checked = !!d.emitCoords;
    $("defEmitManifest").checked = d.emitManifest;
    $("defTightBounds").checked = d.tightBounds;
    $("defExtractContour").checked = d.extractContour;
    $("defSplitPanels").checked = !!d.splitPanels;
    $("defPreserveVectors").checked = !!d.preserveVectors;
    $("defTightLabelMasks").checked = !!d.tightLabelMasks;
    $("defMaskStyle").value = d.maskStyle;
    $("defMaskColor").value = d.maskColorHex;
    $("defMaskMode").value = d.maskMode;
    $("defPreferPolygon").checked = d.preferPolygonMasks;
    $("defProvider").value = d.defaultProvider;
    $("defAutoInstall").checked = d.autoInstallRuntime;
    $("defOffline").checked = d.offlineByDefault;
    $("defTextFormat").value = d.textFormat;
    $("defExcludeHf").checked = d.excludeHeadersFooters;
    $("defDeHyphenate").checked = d.deHyphenate;
    $("defNormLig").checked = d.normalizeLigatures;

    $("confSlider").value = s.model.confidenceThreshold; $("confVal").textContent = Number(s.model.confidenceThreshold).toFixed(2);
    $("iouSlider").value = s.model.iouThreshold; $("iouVal").textContent = Number(s.model.iouThreshold).toFixed(2);

    $("modelSummary").innerHTML = `
      <div class="kv"><div class="k">Model</div><div class="v">${s.model.modelName}</div></div>
      <div class="kv"><div class="k">Engine</div><div class="v">${s.model.inferenceEngine}</div></div>
      <div class="kv"><div class="k">Input Tensor</div><div class="v">1x3x${s.model.inputHeight}x${s.model.inputWidth}</div></div>
      <div class="kv"><div class="k">Opset / IR</div><div class="v">v${s.model.opsetVersion} / IR ${s.model.irVersion}</div></div>`;

    const slots = s.model.slots || [];
    $("slotList").innerHTML = slots.length === 0
      ? `<div class="muted" style="font-size:12.5px;color:var(--muted);">No Tier-2 auxiliary slots configured yet (segmentation / text-det).</div>`
      : slots.map(sl => `<div class="slot-row"><div><strong>[${sl.role}]</strong> ${sl.modelName} <span style="color:var(--muted)">(${sl.inputWidth}x${sl.inputHeight}, conf=${sl.confidenceThreshold})</span></div><button type="button" class="btn danger" data-reset-role="${sl.role}">Remove</button></div>`).join("");

    $("slotList").querySelectorAll("[data-reset-role]").forEach(btn => {
      btn.onclick = async () => {
        try {
          await api("/api/model/reset", "POST", { role: btn.dataset.resetRole });
          toast(`Removed ${btn.dataset.resetRole} slot.`);
          await loadState();
        } catch (e) { toast(e.message, true); }
      };
    });

    const mb = (s.runtime.totalInstalledBytes / (1024 * 1024)).toFixed(2);
    $("runtimeSummary").innerHTML = `
      <div class="kv"><div class="k">Runtime</div><div class="v">${s.runtime.isInstalled ? "Installed (" + s.runtime.installedProvider + ")" : "Not installed"}</div></div>
      <div class="kv"><div class="k">DocLayout Model</div><div class="v">${s.runtime.pretrainedModelInstalled ? "Installed" : "Not downloaded"}</div></div>
      <div class="kv"><div class="k">Disk Footprint</div><div class="v">${mb} MB</div></div>`;

    const cacheMb = (s.cache.totalBytes / (1024 * 1024)).toFixed(2);
    $("cacheSummary").innerHTML = `
      <div class="kv"><div class="k">Cached Docs</div><div class="v">${s.cache.cachedDocumentCount}</div></div>
      <div class="kv"><div class="k">Orphan Temps</div><div class="v">${s.cache.orphanTempCount}</div></div>
      <div class="kv"><div class="k">Stale Entries</div><div class="v">${s.cache.staleRegistryCount}</div></div>
      <div class="kv"><div class="k">Cache Size</div><div class="v">${cacheMb} MB</div></div>`;

    drawMaskPreview();
    setDirty(false);
  }

  async function loadState() {
    try {
      const state = await api("/api/state");
      renderState(state);
    } catch (e) { toast("Failed loading state: " + e.message, true); }
  }

  $("tabNav").querySelectorAll("button").forEach(btn => {
    btn.onclick = () => {
      $("tabNav").querySelectorAll("button").forEach(b => b.classList.remove("active"));
      document.querySelectorAll(".panel").forEach(p => p.classList.remove("active"));
      btn.classList.add("active");
      $("tab-" + btn.dataset.tab).classList.add("active");
    };
  });

  $("themeSeg").querySelectorAll("button").forEach(btn => {
    btn.onclick = () => {
      applyTheme(btn.dataset.themeVal);
    };
  });

  ["defFormat","defQuality","defDpi","defPadding","defTableFormat","defMaskPadding","defIncludeCaption","defIncludeMeta","defEmitCoords","defEmitManifest","defTightBounds","defExtractContour","defSplitPanels","defPreserveVectors","defTightLabelMasks","defMaskStyle","defMaskColor","defMaskMode","defPreferPolygon","defProvider","defAutoInstall","defOffline","defTextFormat","defExcludeHf","defDeHyphenate","defNormLig"].forEach(id => {
    $(id).addEventListener("input", () => {
      $("dpiVal").textContent = $("defDpi").value;
      $("padVal").textContent = $("defPadding").value;
      $("maskPadVal").textContent = $("defMaskPadding").value;
      drawMaskPreview();
      setDirty(true);
    });
    $(id).addEventListener("change", () => { drawMaskPreview(); setDirty(true); });
  });

  $("confSlider").oninput = () => $("confVal").textContent = Number($("confSlider").value).toFixed(2);
  $("iouSlider").oninput = () => $("iouVal").textContent = Number($("iouSlider").value).toFixed(2);

  $("btnSaveDefaults").onclick = async () => {
    try {
      await api("/api/defaults", "POST", {
        format: $("defFormat").value,
        dpi: Number($("defDpi").value),
        quality: $("defQuality").value.trim(),
        paddingPx: Number($("defPadding").value),
        includeCaption: $("defIncludeCaption").checked,
        includeMetadata: $("defIncludeMeta").checked,
        emitManifest: $("defEmitManifest").checked,
        tightBounds: $("defTightBounds").checked,
        extractContour: $("defExtractContour").checked,
        maskStyle: $("defMaskStyle").value,
        maskColorHex: $("defMaskColor").value.trim(),
        maskMode: $("defMaskMode").value,
        preferPolygonMasks: $("defPreferPolygon").checked,
        defaultProvider: $("defProvider").value,
        autoInstallRuntime: $("defAutoInstall").checked,
        offlineByDefault: $("defOffline").checked,
        textFormat: $("defTextFormat").value,
        excludeHeadersFooters: $("defExcludeHf").checked,
        deHyphenate: $("defDeHyphenate").checked,
        normalizeLigatures: $("defNormLig").checked,
        tightLabelMasks: $("defTightLabelMasks").checked,
        maskPaddingPx: Number($("defMaskPadding").value),
        emitCoords: $("defEmitCoords").checked,
        tableFormat: $("defTableFormat").value,
        splitPanels: $("defSplitPanels").checked,
        preserveVectors: $("defPreserveVectors").checked
      });
      toast("Defaults saved.");
      await loadState();
    } catch (e) { toast(e.message, true); }
  };

  $("btnResetDefaults").onclick = async () => {
    try {
      await api("/api/defaults/reset", "POST", {});
      toast("Defaults reset to factory settings.");
      await loadState();
    } catch (e) { toast(e.message, true); }
  };

  $("btnSaveThresholds").onclick = async () => {
    try {
      await api("/api/model/threshold", "POST", {
        confidenceThreshold: Number($("confSlider").value),
        iouThreshold: Number($("iouSlider").value),
        role: "layout"
      });
      toast("Model thresholds updated.");
      await loadState();
    } catch (e) { toast(e.message, true); }
  };

  $("btnResetModel").onclick = async () => {
    try {
      await api("/api/model/reset", "POST", { role: "layout" });
      toast("Layout model reset.");
      await loadState();
    } catch (e) { toast(e.message, true); }
  };

  $("btnSetModelSlot").onclick = async () => {
    const p = $("slotPath").value.trim();
    if (!p) { toast("Enter a local .onnx path first.", true); return; }
    try {
      await api("/api/model/set", "POST", { role: $("slotRole").value, modelPath: p });
      $("slotPath").value = "";
      toast("Model slot registered.");
      await loadState();
    } catch (e) { toast(e.message, true); }
  };

  $("btnInstallRuntime").onclick = async () => {
    $("btnInstallRuntime").disabled = true;
    toast("Installing ONNX Runtime + DocLayout-YOLO...");
    try {
      await api("/api/runtime/install", "POST", { provider: $("defProvider").value, includeModel: true, force: false });
      toast("Runtime installation complete.");
      await loadState();
    } catch (e) { toast(e.message, true); }
    finally { $("btnInstallRuntime").disabled = false; }
  };

  $("btnUninstallRuntime").onclick = async () => {
    $("btnUninstallRuntime").disabled = true;
    try {
      await api("/api/runtime/uninstall", "POST", { keepModel: false });
      toast("Runtime uninstalled.");
      await loadState();
    } catch (e) { toast(e.message, true); }
    finally { $("btnUninstallRuntime").disabled = false; }
  };

  $("btnClearCache").onclick = async () => {
    try {
      const r = await api("/api/cache/clear", "POST", { includeProjects: false });
      toast(`Cleared ${r.removedDocuments} doc(s), freed ${(r.freedBytes / (1024 * 1024)).toFixed(2)} MB.`);
      await loadState();
    } catch (e) { toast(e.message, true); }
  };

  loadState();
})();
</script>
</body>
</html>
""";
    }
}
