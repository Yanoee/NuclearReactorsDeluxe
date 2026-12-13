const $ = (s, el = document) => el.querySelector(s);
const $$ = (s, el = document) => [...el.querySelectorAll(s)];
const pages = $$("template").map(t => ({ id: t.id, title: t.dataset.title, group: t.dataset.group, tpl: t, text: t.content.textContent.replace(/\s+/g, " ") }));

// ---- sidebar ----
let lastGroup = "";
$("#nav").innerHTML = pages.map(p => {
  const head = p.group !== lastGroup ? `<h6>${(lastGroup = p.group)}</h6>` : "";
  return `${head}<a href="#/${p.id}" data-id="${p.id}">${p.title}</a>`;
}).join("");

// ---- router ----
function show() {
  const id = location.hash.replace(/^#\/?/, "").split("#")[0] || "overview";
  const i = Math.max(0, pages.findIndex(p => p.id === id));
  const p = pages[i];
  const page = $("#page");
  page.innerHTML = ""; page.appendChild(p.tpl.content.cloneNode(true));
  page.style.animation = "none"; page.offsetWidth; page.style.animation = "";
  document.title = `${p.title} · NuclearReactors Deluxe`;
  $$("#nav a").forEach(a => a.classList.toggle("on", a.dataset.id === p.id));
  const prev = pages[i - 1], next = pages[i + 1];
  $("#pager").innerHTML = (prev ? `<a href="#/${prev.id}"><small>Previous</small>${prev.title}</a>` : "<span></span>") +
    (next ? `<a class="next" href="#/${next.id}"><small>Next</small>${next.title}</a>` : "");
  $("#toc").innerHTML = $$("h2[id]", page).map(h => `<a href="#/${p.id}#${h.id}" data-h="${h.id}">${h.textContent}</a>`).join("") || "<span style='color:var(--muted)'>-</span>";
  $$("#toc a").forEach(a => a.onclick = e => { e.preventDefault(); $("#" + a.dataset.h).scrollIntoView({ behavior: "smooth" }); });
  window.scrollTo(0, 0);
  $("#side").classList.remove("open");
  widgets(page);
}
window.addEventListener("hashchange", show);
const spy = () => {
  const hs = $$("#page h2[id]"); let cur = hs[0];
  hs.forEach(h => { if (h.getBoundingClientRect().top < 140) cur = h; });
  $$("#toc a").forEach(a => a.classList.toggle("on", cur && a.dataset.h === cur.id));
};
window.addEventListener("scroll", spy, { passive: true });

// ---- header buttons ----
$("#burger").onclick = () => $("#side").classList.toggle("open");
const setTheme = t => { document.documentElement.dataset.theme = t; localStorage.theme = t; $("#theme").textContent = t === "dark" ? "☾" : "☀"; };
setTheme(document.documentElement.dataset.theme);
$("#theme").onclick = () => setTheme(document.documentElement.dataset.theme === "dark" ? "light" : "dark");
const water = $("#water"); water.volume = 0.35;
const soundIcon = on => { $("#sound").textContent = on ? "🔊" : "🔈"; $("#sound").classList.toggle("on", on); };
water.onplay = () => soundIcon(true); water.onpause = () => soundIcon(false);
$("#sound").onclick = e => {
  e.stopPropagation();
  if (water.paused) { localStorage.mute = ""; water.play(); } else { localStorage.mute = "1"; water.pause(); }
};
// start on load; if the browser blocks it, start on the first touch of the page
if (!localStorage.mute) water.play().catch(() => {
  const go = () => { if (!localStorage.mute) water.play(); ["pointerdown", "keydown", "wheel", "touchstart"].forEach(t => removeEventListener(t, go)); };
  ["pointerdown", "keydown", "wheel", "touchstart"].forEach(t => addEventListener(t, go));
});

// ---- search palette (Ctrl K or /) ----
const pal = $("#palette"), q = $("#q");
const openPal = () => { pal.classList.add("on"); q.value = ""; find(); q.focus(); };
$("#searchBtn").onclick = openPal;
pal.onclick = e => { if (e.target === pal) pal.classList.remove("on"); };
document.addEventListener("keydown", e => {
  if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "k" || e.key === "/" && !/input|textarea/i.test(document.activeElement.tagName)) { e.preventDefault(); openPal(); }
  if (e.key === "Escape") { pal.classList.remove("on"); $("#lightbox").classList.remove("on"); }
});
let sel = 0;
function find() {
  const s = q.value.trim().toLowerCase();
  const hits = pages.filter(p => !s || p.title.toLowerCase().includes(s) || p.text.toLowerCase().includes(s)).slice(0, 12);
  $("#results").innerHTML = hits.map((p, k) => {
    const at = s ? p.text.toLowerCase().indexOf(s) : -1;
    const snip = at >= 0 ? p.text.slice(Math.max(0, at - 40), at + 70).replace(new RegExp(s.replace(/[.*+?^${}()|[\]\\]/g, "\\$&"), "ig"), m => `<mark>${m}</mark>`) : p.group;
    return `<a href="#/${p.id}" class="${k === sel ? "on" : ""}">${p.title}<small>…${snip}…</small></a>`;
  }).join("") || "<p style='padding:12px;color:var(--muted)'>Nothing found.</p>";
  $$("#results a").forEach(a => a.onclick = () => pal.classList.remove("on"));
}
q.oninput = () => { sel = 0; find(); };
q.onkeydown = e => {
  const rs = $$("#results a");
  if (e.key === "ArrowDown") { sel = Math.min(rs.length - 1, sel + 1); } else if (e.key === "ArrowUp") { sel = Math.max(0, sel - 1); }
  else if (e.key === "Enter" && rs[sel]) { location.hash = rs[sel].getAttribute("href"); pal.classList.remove("on"); return; } else return;
  e.preventDefault(); rs.forEach((a, k) => a.classList.toggle("on", k === sel));
};

// ---- lightbox ----
document.addEventListener("click", e => {
  if (e.target.matches("img.shot")) { $("#lightbox img").src = e.target.src; $("#lightbox").classList.add("on"); }
  else if (e.target.closest("#lightbox")) $("#lightbox").classList.remove("on");
});

// ---- the sea: green water, light shafts, rising bubbles, drifting specks ----
const sea = $("#sea"), g = sea.getContext("2d");
let W, H, bubbles = [], specks = [];
function size() {
  W = sea.width = innerWidth; H = sea.height = innerHeight;
  bubbles = Array.from({ length: Math.round(W / 22) }, () => bubble(true));
  specks = Array.from({ length: Math.round(W / 9) }, () => ({ x: Math.random() * W, y: Math.random() * H, r: Math.random() * 1.4 + .3, v: Math.random() * .15 + .05, p: Math.random() * 6 }));
}
const bubble = any => ({ x: Math.random() * W, y: any ? Math.random() * H : H + 20, r: Math.random() ** 2 * 6 + 1.2, v: Math.random() * .6 + .35, w: Math.random() * 6, p: Math.random() * 6 });
addEventListener("resize", size); size();
function drawSea(t) {
  const dark = document.documentElement.dataset.theme === "dark";
  const bg = g.createLinearGradient(0, 0, 0, H);
  if (dark) { bg.addColorStop(0, "#0b3a2c"); bg.addColorStop(.45, "#06231b"); bg.addColorStop(1, "#020a08"); }
  else { bg.addColorStop(0, "#d6efe5"); bg.addColorStop(.5, "#c3e4d7"); bg.addColorStop(1, "#a9d3c4"); }
  g.fillStyle = bg; g.fillRect(0, 0, W, H);
  // light shafts from the surface, swaying
  g.globalCompositeOperation = dark ? "lighter" : "source-over";
  for (let k = 0; k < 6; k++) {
    const x = W * (k + .5) / 6 + Math.sin(t / 4000 + k * 1.7) * 60, w = 70 + 40 * Math.sin(t / 3000 + k);
    const sh = g.createLinearGradient(0, 0, 0, H * .85);
    const a = (dark ? .05 : .22) * (.6 + .4 * Math.sin(t / 2500 + k * 2.1));
    sh.addColorStop(0, `rgba(${dark ? "120,255,200" : "255,255,255"},${a})`); sh.addColorStop(1, "rgba(120,255,200,0)");
    g.fillStyle = sh; g.beginPath(); g.moveTo(x - w * .3, 0); g.lineTo(x + w * .3, 0); g.lineTo(x + w * 1.6 + 120, H * .85); g.lineTo(x - w * .4 + 120, H * .85); g.fill();
  }
  g.globalCompositeOperation = "source-over";
  // marine snow
  g.fillStyle = dark ? "rgba(180,230,210,.25)" : "rgba(40,90,75,.18)";
  specks.forEach(s => { s.y += s.v; s.x += Math.sin(t / 2000 + s.p) * .15; if (s.y > H) { s.y = -5; s.x = Math.random() * W; } g.beginPath(); g.arc(s.x, s.y, s.r, 0, 7); g.fill(); });
  // bubbles
  bubbles.forEach((b, i) => {
    b.y -= b.v * (1 + b.r / 8); const x = b.x + Math.sin(t / 700 + b.p) * b.w;
    if (b.y < -20) bubbles[i] = bubble(false);
    g.beginPath(); g.arc(x, b.y, b.r, 0, 7);
    g.strokeStyle = dark ? "rgba(190,255,230,.35)" : "rgba(30,110,85,.3)"; g.lineWidth = 1; g.stroke();
    g.fillStyle = dark ? "rgba(190,255,230,.06)" : "rgba(255,255,255,.35)"; g.fill();
    g.beginPath(); g.arc(x - b.r * .35, b.y - b.r * .35, b.r * .25, 0, 7); g.fillStyle = dark ? "rgba(255,255,255,.5)" : "rgba(255,255,255,.8)"; g.fill();
  });
  requestAnimationFrame(drawSea);
}
requestAnimationFrame(drawSea);

// ---- page widgets ----
function widgets(page) {
  // plant diagram
  const PARTS = {
    core: ["Core", "Fuel canisters and control rods. Rods out: power up. Still makes heat after shutdown."],
    pzr: ["Pressurizer", "Holds the primary at pressure so it never boils. PORV vents it if too high."],
    pumps: ["Primary pumps", "Two. OFF / SLOW / FAST. Lose them at power: SCRAM."],
    sg: ["Steam generator", "Primary heat boils the secondary water. Loops never mix."],
    turbine: ["Turbine", "Steam spins it. Runs up, then takes load. Runback if short of steam."],
    gen: ["Generator", "Turbine power to the sub's grid."],
    cond: ["Condenser", "Steam back to water. The steam dump sends spare steam here."],
  };
  $$(".part", page).forEach(p => p.onclick = () => {
    $$(".part", page).forEach(x => x.classList.remove("on")); p.classList.add("on");
    const [t, d] = PARTS[p.dataset.k]; $("#plantCard").innerHTML = `<b>${t}</b><p>${d}</p>`;
  });
  // tabs
  $$(".tabs", page).forEach(box => {
    const bs = $$(".tabbar button", box), ts = $$(".tab", box);
    bs.forEach((b, i) => b.onclick = () => { bs.forEach(x => x.classList.remove("on")); ts.forEach(x => x.classList.remove("on")); b.classList.add("on"); ts[i].classList.add("on"); });
  });
  // annunciator
  const an = $("#annun", page);
  if (an) {
    DATA.tiles.forEach(t => {
      const d = document.createElement("div"); d.className = `ann ${t.colour}`; d.textContent = t.name;
      d.onmouseenter = () => ($("#tileInfo").textContent = `${t.colour.toUpperCase()} · ${t.name}: ${t.text}`);
      an.appendChild(d);
    });
    const blink = setInterval(() => {
      if (!document.body.contains(an)) return clearInterval(blink);
      const tiles = $$(".ann", an); tiles.forEach(t => Math.random() < .1 && t.classList.toggle("lit"));
      const t = tiles[Math.floor(Math.random() * tiles.length)]; if (t.classList.contains("Red")) t.classList.add("lit", "flash");
      setTimeout(() => t.classList.remove("flash"), 2500);
    }, 1500);
  }
  // fuel row
  if ($("#fuelrow", page)) $("#fuelrow").innerHTML = DATA.items.filter(i => i.id.startsWith("nuc_fuel_")).map(i => `<img src="media/items/${i.id}.png" title="${i.name}" alt="">`).join("");
  // fire countdown
  if ($("#cdBtn", page)) {
    let cd = null;
    const set = n => { $("#cdNum").textContent = n; $("#cdArc").style.strokeDashoffset = 327 * (1 - n / 10); };
    $("#cdBtn").onclick = () => { clearInterval(cd); let n = 10; set(n); cd = setInterval(() => { n--; set(n); if (n <= 0) { clearInterval(cd); $("#cdNum").textContent = "💨"; } }, 1000); };
    $("#cdAbort").onclick = () => { clearInterval(cd); $("#cdNum").textContent = "OFF"; $("#cdArc").style.strokeDashoffset = 327; };
  }
  // items
  if ($("#itemGrid", page)) {
    const groups = ["All", ...new Set(DATA.items.map(i => i.group))]; let group = "All";
    const fill = () => {
      $("#itemGrid").innerHTML = DATA.items.filter(i => group === "All" || i.group === group)
        .map((i, k) => `<div class="item" style="animation-delay:${k * 18}ms"><img src="media/items/${i.id}.png" alt=""><b>${i.name}</b><p>${i.text}</p></div>`).join("");
      $$(".item").forEach(el => el.onclick = () => el.classList.toggle("open"));
    };
    $("#filters").innerHTML = groups.map(x => `<button class="${x === "All" ? "on" : ""}">${x}</button>`).join("");
    $$("#filters button").forEach(b => b.onclick = () => { $$("#filters button").forEach(x => x.classList.remove("on")); b.classList.add("on"); group = b.textContent; fill(); });
    fill();
  }
  // gallery
  if ($("#gallery", page)) $("#gallery").innerHTML = DATA.shots.map(f => `<img class="shot" src="media/${f}" alt="">`).join("");
  // simulator
  if ($("#trend", page)) startSim();
}

// ---- simulator: toy kinetics, temperature feedback, decay heat, iodine/xenon ----
function startSim() {
  const S = { P: 1e-6, D: 0, T: 50, I: 0, X: 0, rods: 0, drive: 0, flow: 1, trip: "", hist: [] };
  const rods = $("#rods");
  rods.oninput = () => { if (!S.trip) S.rods = +rods.value; $("#rodsOut").textContent = rods.value + " %"; };
  $$("#pumps button").forEach(b => b.onclick = () => { $$("#pumps button").forEach(c => c.classList.remove("on")); b.classList.add("on"); S.flow = +b.dataset.v; });
  const trip = why => { if (S.trip) return; S.trip = why; S.rods = 0; S.drive = 0; rods.value = 0; rods.disabled = true; $("#rodsOut").textContent = "0 %"; $("#firstOut").textContent = "FIRST OUT: " + why; };
  $("#scram").onclick = () => trip("MANUAL SCRAM");
  $("#reset").onclick = () => { if (S.P < .05 && S.T < 330) { S.trip = ""; rods.disabled = false; $("#firstOut").textContent = "FIRST OUT: -"; } };
  function step(dt) {
    S.drive += Math.max(-8 * dt, Math.min(8 * dt, S.rods - S.drive));
    const rho = (S.drive / 100) * .024 - .007 - .00004 * (S.T - 50) - .0012 * S.X;
    const before = S.P;
    S.P = Math.min(3, Math.max(1e-6, S.P + S.P * rho / .15 * dt + 1e-6 * dt));
    S.D += (.06 * S.P - S.D) * Math.min(1, dt / 40);
    const heat = S.trip ? S.D : S.P + S.D;
    S.T += (heat * 60 - S.flow * (60 / 260) * (S.T - 40) - .05 * (S.T - 40)) * dt / 1.5;
    S.I += (S.P - S.I / 60) * dt;
    S.X += (S.I / 60 - S.X / 90 - .3 * S.P * S.X) * dt;
    const rate = (S.P - before) / Math.max(before, 1e-6) / dt;
    if (S.P > 1.2) trip("HIGH POWER"); else if (S.T > 340) trip("HIGH TEMP");
    else if (S.flow === 0 && S.P > .05) trip("LOW FLOW"); else if (rate > .5 && S.P > .001) trip("HIGH SUR");
  }
  const css = v => getComputedStyle(document.documentElement).getPropertyValue(v).trim();
  function gauge(id, v, max, col, txt) {
    const c = $(id), x = c.getContext("2d"), a0 = Math.PI * .75, a1 = Math.PI * 2.25;
    x.clearRect(0, 0, 160, 160); x.lineWidth = 12; x.lineCap = "round";
    x.strokeStyle = css("--line"); x.beginPath(); x.arc(80, 84, 60, a0, a1); x.stroke();
    x.strokeStyle = col; x.beginPath(); x.arc(80, 84, 60, a0, a0 + (a1 - a0) * Math.min(1, Math.max(0, v / max))); x.stroke();
    x.fillStyle = css("--head"); x.font = "700 28px Inter"; x.textAlign = "center"; x.fillText(txt, 80, 94);
  }
  let last = performance.now(), acc = 0;
  function loop(t) {
    if (!document.body.contains(rods)) return;
    const dt = Math.min(.1, (t - last) / 1000); last = t;
    for (let i = 0; i < 4; i++) step(dt);
    acc += dt; if (acc > .2) { acc = 0; S.hist.push({ P: S.P, T: S.T, X: S.X }); if (S.hist.length > 300) S.hist.shift(); }
    const tr = $("#trend"), x = tr.getContext("2d"), w = tr.width, h = tr.height;
    x.fillStyle = "#06120e"; x.fillRect(0, 0, w, h); x.strokeStyle = "#12261d"; x.lineWidth = 1;
    for (let y = 0; y < h; y += 25) { x.beginPath(); x.moveTo(0, y); x.lineTo(w, y); x.stroke(); }
    const line = (f, col) => { x.strokeStyle = col; x.lineWidth = 2; x.beginPath(); S.hist.forEach((s, i) => { const y = h - 8 - f(s) * (h - 16); i ? x.lineTo(i * w / 300, y) : x.moveTo(0, y); }); x.stroke(); };
    line(s => Math.min(s.P / 1.25, 1), "#f5b82e"); line(s => (s.T - 40) / 320, "#f0564a"); line(s => Math.min(s.X / 30, 1), "#5ec8ff");
    x.font = "12px JetBrains Mono"; [["POWER", "#f5b82e", 10], ["T-AVG", "#f0564a", 72], ["XENON", "#5ec8ff", 128]].forEach(([l, c, px]) => { x.fillStyle = c; x.fillText(l, px, 16); });
    gauge("#gP", S.P * 100, 125, "#f5b82e", (S.P * 100).toFixed(S.P < .1 ? 2 : 0));
    gauge("#gT", S.T, 360, S.T > 320 ? "#f0564a" : "#f59e42", S.T.toFixed(0));
    gauge("#gX", S.X, 30, "#5ec8ff", S.X.toFixed(1));
    $("#lOn").className = !S.trip && S.P > .02 ? "g" : ""; $("#lTrip").className = S.trip ? "r" : ""; $("#lXe").className = S.X > 8 ? "w" : "";
    requestAnimationFrame(loop);
  }
  requestAnimationFrame(loop);
}

show();
