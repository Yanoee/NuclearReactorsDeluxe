const $ = (s, el = document) => el.querySelector(s);
const $$ = (s, el = document) => [...el.querySelectorAll(s)];
const pages = $$("template").map(t => ({
  id: t.id, title: t.dataset.title, group: t.dataset.group,
  icon: t.dataset.icon || "fa-solid fa-file-lines", tpl: t,
  text: t.content.textContent.replace(/\s+/g, " ").trim()
}));

const GROUP_ICONS = {
  "Getting Started": "fa-solid fa-compass",
  "The Plant": "fa-solid fa-industry",
  "Operation": "fa-solid fa-gauge-high",
  "Fuel & Upgrades": "fa-solid fa-radiation",
  "Safety": "fa-solid fa-shield-halved",
  "Maintenance": "fa-solid fa-screwdriver-wrench",
  "Reference": "fa-solid fa-book"
};

const ITEM_GROUP_ICONS = {
  "All": "fa-solid fa-layer-group",
  "Fuel": "fa-solid fa-fire-flame-simple",
  "Radiation Gear": "fa-solid fa-radiation",
  "Medical And Decon": "fa-solid fa-spray-can-sparkles",
  "Fire And Repair": "fa-solid fa-wrench",
  "Books": "fa-solid fa-book-open"
};

// ---- sidebar ----
const grouped = [];
pages.forEach(p => {
  let g = grouped.find(x => x.name === p.group);
  if (!g) { g = { name: p.group, items: [] }; grouped.push(g); }
  g.items.push(p);
});
$("#nav").innerHTML = grouped.map(g =>
  `<div class="nav-group"><h6><i class="${GROUP_ICONS[g.name] || "fa-solid fa-folder"}"></i>${g.name}</h6>${
    g.items.map(p => `<a href="#/${p.id}" data-id="${p.id}"><i class="${p.icon} nav-ico"></i><span>${p.title}</span></a>`).join("")
  }</div>`
).join("");

// ---- router ----
function show() {
  const raw = location.hash.replace(/^#\/?/, "");
  const [idPart, anchor] = raw.split("#");
  const id = idPart || "overview";
  const i = Math.max(0, pages.findIndex(p => p.id === id));
  const p = pages[i];
  const page = $("#page");
  page.innerHTML = `<div class="crumb"><i class="${GROUP_ICONS[p.group] || "fa-solid fa-folder"}"></i> ${p.group} <i class="fa-solid fa-chevron-right sep"></i> <i class="${p.icon}"></i> ${p.title}</div>`;
  page.appendChild(p.tpl.content.cloneNode(true));
  page.style.animation = "none"; page.offsetWidth; page.style.animation = "";
  document.title = `${p.title} · NuclearReactors Deluxe Wiki`;
  $$("#nav a").forEach(a => a.classList.toggle("on", a.dataset.id === p.id));
  $$("nav.top a").forEach(a => a.classList.toggle("on", a.getAttribute("href") === `#/${p.id}`));

  const prev = pages[i - 1], next = pages[i + 1];
  $("#pager").innerHTML = (prev ? `<a class="prev" href="#/${prev.id}"><small><i class="fa-solid fa-arrow-left"></i> Previous</small>${prev.title}</a>` : "<span></span>") +
    (next ? `<a class="next" href="#/${next.id}"><small>Next <i class="fa-solid fa-arrow-right"></i></small>${next.title}</a>` : "");

  $("#toc").innerHTML = $$("h2[id]", page).map(h => `<a href="#/${p.id}#${h.id}" data-h="${h.id}">${h.textContent}</a>`).join("") || "<span style='color:var(--muted)'>-</span>";
  $$("#toc a").forEach(a => a.onclick = e => {
    e.preventDefault();
    const target = $("#" + a.dataset.h);
    if (target) target.scrollIntoView({ behavior: "smooth" });
  });

  $("#side").classList.remove("open");
  widgets(page);

  if (anchor && $("#" + anchor)) {
    setTimeout(() => $("#" + anchor).scrollIntoView({ behavior: "smooth" }), 30);
  } else {
    window.scrollTo(0, 0);
  }
  spy();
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
const setTheme = t => {
  document.documentElement.dataset.theme = t;
  localStorage.theme = t;
  $("#theme").innerHTML = t === "dark" ? `<i class="fa-solid fa-moon"></i>` : `<i class="fa-solid fa-sun"></i>`;
};
setTheme(document.documentElement.dataset.theme);
$("#theme").onclick = () => setTheme(document.documentElement.dataset.theme === "dark" ? "light" : "dark");

// ---- search palette (Ctrl K or /): searches both wiki pages and items ----
const pal = $("#palette"), q = $("#q");
const openPal = () => { pal.classList.add("on"); q.value = ""; sel = 0; find(); q.focus(); };
$("#searchBtn").onclick = openPal;
pal.onclick = e => { if (e.target === pal) pal.classList.remove("on"); };
document.addEventListener("keydown", e => {
  if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "k" || e.key === "/" && !/input|textarea/i.test(document.activeElement.tagName)) {
    e.preventDefault(); openPal();
  }
  if (e.key === "Escape") { pal.classList.remove("on"); $("#lightbox").classList.remove("on"); }
});

let sel = 0;
function escRe(s) { return s.replace(/[.*+?^${}()|[\]\\]/g, "\\$&"); }
function find() {
  const s = q.value.trim().toLowerCase();
  const re = s ? new RegExp(escRe(s), "ig") : null;
  const pageHits = pages
    .filter(p => !s || p.title.toLowerCase().includes(s) || p.text.toLowerCase().includes(s))
    .slice(0, 8)
    .map(p => {
      const at = s ? p.text.toLowerCase().indexOf(s) : -1;
      const snip = at >= 0 ? "…" + p.text.slice(Math.max(0, at - 36), at + 68).replace(re, m => `<mark>${m}</mark>`) + "…" : p.group;
      return { href: `#/${p.id}`, title: p.title, sub: snip, badge: "Page", icon: p.icon };
    });

  const itemHits = s ? DATA.items
    .filter(i => i.name.toLowerCase().includes(s) || i.text.toLowerCase().includes(s) || i.id.toLowerCase().includes(s))
    .slice(0, 6)
    .map(i => ({ href: "#/items", title: i.name, sub: i.text.replace(re, m => `<mark>${m}</mark>`), badge: i.group, itemQuery: i.name, thumb: `media/items/${i.id}.png` })) : [];

  const all = [...pageHits, ...itemHits];
  $("#results").innerHTML = all.map((r, k) => {
    const lead = r.thumb
      ? `<img class="res-thumb" src="${r.thumb}" alt="">`
      : `<span class="res-ico"><i class="${r.icon}"></i></span>`;
    return `<a href="${r.href}" data-iq="${r.itemQuery || ""}" class="${k === sel ? "on" : ""}">${lead}<div class="res-main"><div><b>${r.title}</b><span class="badge">${r.badge}</span></div><small>${r.sub}</small></div></a>`;
  }).join("") || "<p style='padding:14px;color:var(--muted)'>Nothing found.</p>";

  $$("#results a").forEach(a => a.onclick = () => {
    pal.classList.remove("on");
    if (a.dataset.iq) {
      setTimeout(() => {
        const box = $("#itemSearch");
        if (box) { box.value = a.dataset.iq; box.dispatchEvent(new Event("input")); }
      }, 40);
    }
  });
}
q.oninput = () => { sel = 0; find(); };
q.onkeydown = e => {
  const rs = $$("#results a");
  if (e.key === "ArrowDown") { sel = Math.min(rs.length - 1, sel + 1); }
  else if (e.key === "ArrowUp") { sel = Math.max(0, sel - 1); }
  else if (e.key === "Enter" && rs[sel]) { rs[sel].click(); location.hash = rs[sel].getAttribute("href"); return; }
  else return;
  e.preventDefault();
  rs.forEach((a, k) => a.classList.toggle("on", k === sel));
};

// ---- lightbox ----
document.addEventListener("click", e => {
  if (e.target.matches("img.shot")) { $("#lightbox img").src = e.target.src; $("#lightbox").classList.add("on"); }
  else if (e.target.closest("#lightbox")) $("#lightbox").classList.remove("on");
});

// ---- page widgets ----
function widgets(page) {
  // auto-add Font Awesome icon to callouts that don't already have one
  $$(".callout", page).forEach(c => {
    if (c.querySelector(".callout-ico")) return;
    const ico = c.classList.contains("danger") ? "fa-solid fa-radiation"
      : c.classList.contains("warn") ? "fa-solid fa-triangle-exclamation"
      : "fa-solid fa-circle-info";
    const wrap = document.createElement("div");
    while (c.firstChild) wrap.appendChild(c.firstChild);
    const iEl = document.createElement("i");
    iEl.className = `${ico} callout-ico`;
    c.appendChild(iEl);
    c.appendChild(wrap);
  });
  // interactive plant diagram
  const PARTS = {
    core: ["Reactor Core", "Holds up to 3 fuel canisters (4 with Hafnium Control Rods) plus the central rod and control bank. Produces decay heat even after shutdown."],
    pzr: ["Pressurizer", "Electric heaters maintain primary pressure at 15.5 MPa so the coolant never boils. PORV relieves overpressure at 16.2 MPa."],
    pumps: ["Primary Coolant Pumps", "Two pumps (OFF / SLOW / FAST). Require turbine, diesel, or battery power. Losing flow at power trips the reactor."],
    sg: ["Steam Generator", "Transfers primary heat into secondary steam without mixing the two loops. Fouling (G1) reduces heat transfer."],
    turbine: ["Main Turbine (TG-1)", "Spins up once core &gt; 285 °C and steam &gt; 4 MPa. Unloads automatically (runback) if steam runs short."],
    gen: ["Main Generator", "Converts turbine shaft power into electrical output for the sub's grid and the plant's own auxiliary load."],
    cond: ["Condenser", "Condenses exhaust and dumped steam back into feedwater. Low vacuum (T4) cuts output by 25 %."],
  };
  $$(".part", page).forEach(p => p.onclick = () => {
    $$(".part", page).forEach(x => x.classList.remove("on")); p.classList.add("on");
    const [t, d] = PARTS[p.dataset.k];
    $("#plantCard").innerHTML = `<b>${t}</b><p>${d}</p>`;
  });

  // tabs
  $$(".tabs", page).forEach(box => {
    const bs = $$(".tabbar button", box), ts = $$(".tab", box);
    bs.forEach((b, i) => b.onclick = () => {
      bs.forEach(x => x.classList.remove("on")); ts.forEach(x => x.classList.remove("on"));
      b.classList.add("on"); ts[i].classList.add("on");
    });
  });

  // clean annunciator reference (no random flashing)
  const an = $("#annun", page);
  if (an) {
    const showTile = (el, t) => {
      $$(".ann", an).forEach(x => x.classList.remove("lit"));
      el.classList.add("lit");
      $("#tileInfo").textContent = `${t.colour.toUpperCase()} · ${t.name}: ${t.text}`;
    };
    DATA.tiles.forEach((t, idx) => {
      const d = document.createElement("div");
      d.className = `ann ${t.colour}`;
      d.textContent = t.name;
      d.onmouseenter = () => showTile(d, t);
      d.onclick = () => showTile(d, t);
      an.appendChild(d);
      if (idx === 0) showTile(d, t);
    });
  }

  // fuel icon row
  if ($("#fuelrow", page)) {
    $("#fuelrow").innerHTML = DATA.items
      .filter(i => i.id.startsWith("nuc_fuel_"))
      .map(i => `<div class="fuel-chip"><img src="media/items/${i.id}.png" alt=""><span>${i.name.replace(" Fuel Canister", "")}</span></div>`)
      .join("");
  }

  // searchable item catalog
  if ($("#itemGrid", page)) {
    const groups = ["All", ...new Set(DATA.items.map(i => i.group))];
    let group = "All", term = "";
    const fill = () => {
      const filtered = DATA.items.filter(i =>
        (group === "All" || i.group === group) &&
        (!term || i.name.toLowerCase().includes(term) || i.text.toLowerCase().includes(term) || i.id.toLowerCase().includes(term))
      );
      $("#itemGrid").innerHTML = filtered.map(i =>
        `<div class="item"><img src="media/items/${i.id}.png" alt=""><div class="item-body"><b>${i.name}</b><small>${i.group}</small><p>${i.text}</p></div></div>`
      ).join("") || "<p style='color:var(--muted)'>No matching items.</p>";
    };
    $("#filters").innerHTML = groups.map(x =>
      `<button data-g="${x}" class="${x === "All" ? "on" : ""}"><i class="${ITEM_GROUP_ICONS[x] || "fa-solid fa-tag"}"></i><span>${x}</span></button>`
    ).join("");
    $$("#filters button").forEach(b => b.onclick = () => {
      $$("#filters button").forEach(x => x.classList.remove("on"));
      b.classList.add("on"); group = b.dataset.g; fill();
    });
    $("#itemSearch").oninput = e => { term = e.target.value.trim().toLowerCase(); fill(); };
    fill();
  }

  // screenshot gallery
  if ($("#gallery", page)) {
    $("#gallery").innerHTML = DATA.shots.map(f => `<img class="shot" src="media/${f}" alt="">`).join("");
  }
}

show();
