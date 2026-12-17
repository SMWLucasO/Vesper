"use strict";

// An offline design review. No file pickers, media devices or network calls.
const $ = selector => document.querySelector(selector);
const all = selector => [...document.querySelectorAll(selector)];
const sheets = {
  library: ["01-library", "Button states, fields, switches, tracks and symbols."],
  receivers: ["02-receivers", "Source selection, TV discovery, playback modes and resume."],
  playback: ["03-playback", "Transport, streaming measurements, TV volume and shared sound."],
  sharing: ["04-sharing", "Displays, app windows, audio scope and empty lists."],
  dialogs: ["05-dialogs", "Link, address and time prompts, setup, shortcuts and feedback."],
  states: ["06-states", "Adaptive playback, missing controls and interrupted sessions."]
};

function showPage() {
  const [hash, view] = location.hash.slice(1).split("/");
  const key = Object.hasOwn(sheets, hash) ? hash : "library";
  const demo = view === "try";
  const [file, description] = sheets[key];
  const nav = all("nav a").find(a => a.hash.split("/")[0] === "#" + key);
  const title = nav.lastChild.textContent;
  $("#page-title").textContent = title;
  document.title = title + " · Vesper";
  $("#sheet-link").hash = key;
  $("#demo-link").hash = key + "/try";
  for (const link of all("nav a, header a")) {
    if (link === nav || link.id === (demo ? "demo-link" : "sheet-link")) link.setAttribute("aria-current", "page");
    else link.removeAttribute("aria-current");
  }
  for (const link of all("nav a")) {
    link.hash = link.hash.split("/")[0] + (demo ? "/try" : "");
  }
  $("#sheet").hidden = demo;
  $("#demos").hidden = !demo;
  for (const section of all("#demos section")) section.hidden = section.id !== "try-" + key;
  $("#plate").src = $("#original").href = $("#zoom").href = file + ".png";
  $("#plate").alt = title + ". " + description;
  $("#caption").textContent = description;
  $("#result").textContent = "";
  setModeOpen(false);
  nav.scrollIntoView({block: "nearest", inline: "nearest"});
  window.scrollTo(0, 0);
}

const icons = {
  folder: "M2 6V4Q2 3 3 3H8L10 6H17Q18 6 18 7V15Q18 16 17 16H3Q2 16 2 15ZM2 7H18",
  link: "M7 10L4 13A3 3 0 0 0 8 17L12 13M13 10L16 7A3 3 0 0 0 12 3L8 7M7 13L13 7",
  screen: "M3 3H17Q18 3 18 4V13Q18 14 17 14H3Q2 14 2 13V4Q2 3 3 3ZM10 14V17M6 17H14",
  window: "M2 3H18V17H2ZM2 7H18M5 5H5.1M8 5H8.1",
  cast: "M2 7V3H18V16H11M2 9Q9 9 9 16M2 12Q6 12 6 16M2 15V16H3",
  volume: "M2 7H5L10 3V17L5 13H2ZM13 7Q16 10 13 13M15 4Q21 10 15 16",
  refresh: "M17 7A7.5 7.5 0 1 0 17 13M17 2V7H12",
  up: "M4 13L10 7L16 13",
  check: "M3 10L8 15L17 5",
  plus: "M3 10H17M10 3V17",
  close: "M4 4L16 16M16 4L4 16",
  clock: "M18 10A8 8 0 1 1 2 10A8 8 0 1 1 18 10ZM10 5V10L13 12",
  bolt: "M8 2H15L11 8H16L6 18L8 11H4Z",
  alert: "M10 2L19 17H1ZM10 7V11M10 14V14.1",
  help: "M18 10A8 8 0 1 1 2 10A8 8 0 1 1 18 10ZM7 8A3 3 0 1 1 10 11V12M10 15V15.1",
  play: "M5 3L16 10L5 17Z",
  pause: "M5 3H8V17H5ZM12 3H15V17H12Z",
  stop: "M4 4H16V16H4Z",
  back: "M3 9Q10 1 17 10M3 4V9H8",
  forward: "M17 9Q10 1 3 10M17 4V9H12"
};

function icon(name) {
  const solid = ["play", "stop"].includes(name) ? 'fill="currentColor"' : "";
  return '<svg class="icon" aria-hidden="true" viewBox="0 0 20 20"><path ' +
    solid + ' d="' + icons[name] + '"/></svg>';
}

for (const node of all("[data-icon]")) node.insertAdjacentHTML("afterbegin", icon(node.dataset.icon));
for (const name of Object.keys(icons)) {
  $("#symbols").insertAdjacentHTML("beforeend", "<span>" + icon(name) + name + "</span>");
}
const style = getComputedStyle(document.documentElement);
for (const role of ["Paper", "Panel", "Raised", "Hover", "Selected", "Line", "Rail", "Accent",
  "AccentHover", "AccentPressed", "White", "Muted", "Disabled", "OnAccent", "Focus", "Alert"]) {
  const variable = "--" + role.replace(/[a-z][A-Z]/g, s => s[0] + "-" + s[1]).toLowerCase();
  const hex = style.getPropertyValue(variable).trim();
  $("#inks").insertAdjacentHTML("beforeend", '<div class="ink" style="--color:' + hex + '">' +
    role + "<small>" + hex + "</small></div>");
}

for (const button of all("[data-toggle]")) {
  const initial = button.textContent;
  button.onclick = () => {
    const next = button.textContent === initial;
    button.textContent = next ? button.dataset.toggle : initial;
    if (button.dataset.icon) button.insertAdjacentHTML("afterbegin", icon(next ? "pause" : "play"));
  };
}
for (const button of all("[data-go]")) button.onclick = () => { location.hash = button.dataset.go + "/try"; };
$("[data-switch]").onclick = () => { $("#details").hidden = !$("#details").hidden; };

function setActive(buttons, selected) {
  for (const button of buttons) button.setAttribute("aria-pressed", String(button === selected));
}

// Only constant specimen data enters this renderer. Prompt text never enters the DOM.
function choices(container, rows, selected) {
  container.innerHTML = rows.map(([name, detail, symbol], i) =>
    '<label><input type="radio" name="' + container.id + '" value="' + i + '"' +
    (i === selected ? " checked" : "") + ">" + (symbol ? icon(symbol) : "") +
    "<span>" + name + "<small>" + detail + "</small></span>" + icon("check") + "</label>"
  ).join("");
}

const devices = [
  ["Hisense 50A72NQ", "DLNA · 192.168.1.34", "screen"],
  ["Living Room", "Google Cast · 192.168.1.18", "cast"]
];
const modes = [
  ["Direct play", "Original quality, no conversion"],
  ["Adaptive 4K", "NVIDIA HEVC · compressed · DLNA"],
  ["Weak Wi-Fi", "Up to 480p · no seeking"],
  ["Smaller MP4", "Up to 480p · seekable"],
  ["Compatible MP4", "Up to 1080p · stereo"]
];
choices($("#devices"), devices, 0);
choices($("#modes"), modes, 0);
$(".cover").append($(".brand svg").cloneNode(true));
function updateReceiver() {
  const tv = $("#devices :checked");
  const mode = Number($("#modes :checked").value);
  const mismatch = mode === 1 && tv?.value === "1";
  $("#mode-name").innerHTML = modes[mode][0] + "<small>" +
    (mismatch ? "Choose a DLNA TV or use Direct play" : modes[mode][1]) + "</small>";
  $("#cast").disabled = mismatch || !tv || $("#spec").hidden || $("#devices").hidden;
  $("#tv-name").textContent = devices[tv?.value ?? 0][0];
}
function setModeOpen(open) {
  $("#modes").hidden = !open;
  $("#mode").setAttribute("aria-expanded", String(open));
  if (open) $("#modes :checked").focus();
}
$("#mode").onclick = () => setModeOpen($("#modes").hidden);
$("#modes").onchange = updateReceiver;
$("#modes").onclick = event => {
  if (event.target.matches("input")) {
    setModeOpen(false);
    $("#mode").focus();
  }
};
document.addEventListener("click", event => {
  if (!event.target.closest(".relative")) setModeOpen(false);
});
document.addEventListener("keydown", event => {
  if (!$("#modes").hidden && (event.key === "Escape" || event.key === "Enter")) {
    event.preventDefault();
    setModeOpen(false);
    $("#mode").focus();
  }
});
$("#devices").onchange = updateReceiver;
function chooseFile(link = false) {
  $("#spec").hidden = false;
  $("#movie").textContent = link ? "Evening at the lake" : "Midnight in Iceland.mkv";
  $("#spec").textContent = link ? "Direct video link" : "MKV  ·  2160p  ·  1:52:15  ·  34.2 GB";
  $("#sample-file").classList.remove("ivory");
  $("#sample-file").innerHTML = icon("folder") + "Change file";
  $(".cover svg").setAttribute("hidden", "");
  updateReceiver();
}
$("#sample-file").onclick = () => chooseFile();
$("#drag").onchange = e => { $("#drop").hidden = !e.target.checked; };
$("#empty").onchange = e => {
  if (e.target.checked) $("#devices").innerHTML = '<div class="message">No TVs found.<small>Enable Content Sharing, then select Rescan.</small></div>';
  else choices($("#devices"), devices, 0);
  updateReceiver();
};
$("#scan").onclick = () => {
  $("#scan").disabled = $("#devices").hidden = true;
  $("#scanning").hidden = false;
  updateReceiver();
  setTimeout(() => {
    $("#scan").disabled = $("#devices").hidden = false;
    $("#scanning").hidden = true;
    $("#empty").checked = false;
    $("#empty").onchange({target: $("#empty")});
  }, 900);
};
updateReceiver();

// Playback and the two independent sound controls.
function timestamp(seconds) {
  const full = new Date(seconds * 1000).toISOString().slice(11, 19);
  return full.startsWith("00:") ? full.slice(3) : full.replace(/^0/, "");
}
function updateRange(range) {
  const val = range.valueAsNumber;
  const percent = 100 * (val - Number(range.min)) / (Number(range.max) - Number(range.min));
  range.style.setProperty("--fill", percent + "%");
  const output = range.id ? $('output[for="' + range.id + '"]') : range.parentElement.querySelector("output");
  if (range.id === "seek") output.value = timestamp(val);
  else if (range.id === "boost") output.value = (val ? "+" : "") + val + " dB";
  else output.value = val;
  range.setAttribute("aria-valuetext", output.value);
  for (const step of range.parentElement.querySelectorAll("[data-step]")) {
    step.disabled = step.dataset.step === "1" ? percent === 100 : percent === 0;
  }
}
function stepBy(range, amount) {
  range.value = range.valueAsNumber + amount;
  updateRange(range);
}
for (const range of all("input[type=range]")) {
  range.oninput = () => updateRange(range);
  updateRange(range);
}
for (const step of all("[data-step]")) {
  step.onclick = () => stepBy(step.parentElement.querySelector("input"), Number(step.dataset.step));
}
$("#offline").onchange = e => {
  $("#volume").hidden = e.target.checked;
  $("#unavailable").hidden = !e.target.checked;
};
for (const id of ["back", "forward"]) {
  $("#" + id).append("10");
  $("#" + id).onclick = () => stepBy($("#seek"), id === "back" ? -10 : 10);
}
function pause(paused) {
  $("#state").textContent = paused ? "Paused" : "Playing on TV";
  $("#pause").setAttribute("aria-label", paused ? "Resume" : "Pause");
  $("#pause").innerHTML = icon(paused ? "play" : "pause");
}
$("#pause").onclick = () => pause($("#pause").getAttribute("aria-label") === "Pause");
function showPlayer(key) {
  setActive(all("[data-player]"), $('[data-player="' + key + '"]'));
  pause(false);
  const live = key === "live";
  for (const block of all(".transport")) block.hidden = block.id !== key;
  $("#state").classList.toggle("sharing", live);
  if (key !== "film") $("#state").textContent = live ? "Sharing entire screen" : "Waiting for TV…";
  $("#transfer").textContent = {
    film: "14.2 GB read on this PC", live: "Display 2 · 1080p · PC audio on", waiting: "No video request yet"
  }[key];
  $("#stop").innerHTML = icon("stop") + (live ? "Stop sharing" : "Stop");
}
for (const button of all("[data-player]")) button.onclick = () => showPlayer(button.dataset.player);
$("#cast").onclick = () => { showPlayer("film"); location.hash = "playback/try"; };
$("#stop").onclick = () => { location.hash = "receivers/try"; };

// The picker resets consent when the selection changes, just like Vesper.
const sources = {
  screen: [["Display 1", "3840 × 2160 · Main display", "screen"], ["Display 2", "2560 × 1440 · Left of main display", "screen"]],
  app: [["Evening edit", "Player", "window"], ["Untitled window", "Adventure", "window"],
    ["Mountain travel photography…", "Browser", "window"], ["Film notes", "Editor", "window"]]
};
function resetAudio() {
  $("#audio").checked = false;
  $("#picked").textContent = "";
  $("#select").disabled = !$("#sources :checked");
}
function showSources(key) {
  const screen = key === "screen";
  setActive(all("[data-source]"), $('[data-source="' + key + '"]'));
  $("#scope").innerHTML = screen
    ? "Include PC audio<small>All PC sound, including notifications.</small>"
    : "Include app audio<small>All windows of this app.</small>";
  $("#select").textContent = screen ? "Select screen" : "Select window";
  if ($("#missing").checked) {
    $("#sources").innerHTML = '<div class="message">' + (screen
      ? "No displays found. Connect a display and refresh."
      : "Open or restore an app window, then choose Refresh.") + "</div>";
  } else choices($("#sources"), sources[key], screen ? 1 : 0);
  $("#audio").disabled = $("#missing").checked;
  resetAudio();
}
const sourceKind = () => $('[data-source][aria-pressed=true]').dataset.source;
for (const button of all("[data-source]")) button.onclick = () => showSources(button.dataset.source);
$("#sources").onchange = resetAudio;
$("#missing").onchange = () => showSources(sourceKind());
$("#refresh").onclick = () => { $("#missing").checked = false; showSources(sourceKind()); };
$("#select").onclick = () => {
  const name = sources[sourceKind()][$("#sources :checked").value][0];
  $("#picked").textContent = name + " selected · Audio " + ($("#audio").checked ? "on" : "off");
};
$("#audio").onchange = () => { $("#picked").textContent = ""; };
$("#cancel").onclick = () => { resetAudio(); location.hash = "receivers/try"; };
showSources("screen");

const prompts = {
  ip: ["Add a receiver", "Enter the local IPv4 address shown in your TV or Chromecast network settings.", "192.168.1.25", "Find TV"],
  link: ["Paste a video link", "Use a public link to a video you have permission to play.", "https://example.org/film.mp4", "Use link"],
  time: ["Start at", "Enter minutes and seconds or hours, minutes and seconds.", "1:02:13", "Set time"]
};
const shortcuts = [
  ["Open a file", "Ctrl + O"], ["Paste a video link", "Ctrl + V"], ["Choose a screen or window", "Ctrl + S"],
  ["Set a start time", "Ctrl + G"], ["Sound controls", "Ctrl + M"], ["Pause or resume", "Space"],
  ["Stop playback or sharing", "Esc"], ["Open help", "F1"]
];
$("#shortcuts").innerHTML = shortcuts.map(([name, key]) => "<dt>" + name + "</dt><dd>" + key + "</dd>").join("");
const help = [
  ["Connect to the same network", "Use the same home network for your PC and TV. Avoid guest Wi-Fi.",
    "Enable sharing", "On Hisense, enable Content Sharing under Mobile Device Connection. Select Rescan to look for your TV."],
  ["Choose a mode", "Direct play sends your original file. YouTube defaults to Highest quality and downloads a temporary copy first.",
    "When the connection slows", "Adaptive 4K needs NVIDIA graphics and a DLNA TV. Weak Wi-Fi reduces local files to 480p or lower."],
  ["Choose the source", "Share a single window or an entire display. Keep the chosen window open and restored.",
    "Include sound", "Audio starts off. Display audio includes all PC sound. App audio includes the app’s other windows."]
];
function showHelp(index) {
  const buttons = all("#help-tabs button");
  setActive(buttons, buttons[index]);
  if (index === 3) $("#help-content").innerHTML = "<dl>" + $("#shortcuts").innerHTML + "</dl>";
  else $("#help-content").innerHTML = help[index].map((line, i) => i % 2
    ? '<p class="detail">' + line + "</p>" : "<strong>" + line + "</strong>").join("");
}
all("#help-tabs button").forEach((button, index) => { button.onclick = () => showHelp(index); });
showHelp(0);
for (const button of all("[data-dialog]")) {
  button.onclick = () => {
    const key = button.dataset.dialog;
    if (key === "help") return $("#help").showModal();
    const [title, detail, sample, submit] = prompts[key];
    $("#prompt-title").textContent = title;
    $("#prompt-detail").textContent = detail;
    $("#entry").value = sample;
    $("#submit").textContent = submit;
    $("#prompt").returnValue = "";
    $("#prompt").dataset.key = key;
    $("#prompt").showModal();
    $("#entry").select();
  };
}
$("#prompt").onclose = () => {
  $("#entry").value = "";
  if ($("#prompt").returnValue !== "confirm") return;
  const key = $("#prompt").dataset.key;
  if (key === "link" && !$("#try-receivers").hidden) chooseFile(true);
  $("#result").textContent = prompts[key][0] + " · Sample confirmed. No data was saved.";
};
$("#dismiss").onclick = () => {
  $("#notice").hidden = true;
  $("#show-notice").hidden = false;
  $("#show-notice").focus();
};
$("#show-notice").onclick = () => {
  $("#notice").hidden = false;
  $("#show-notice").hidden = true;
  $("#dismiss").focus();
};

const phases = [
  ["Waiting for TV…", "No video request yet"],
  ["Buffering…", "Prepared through 50:04"],
  ["Paused", "46:50"],
  ["Playback stalled", "Position unchanged at 46:50"],
  ["TV status unavailable", "Last reported at 46:50"],
  ["Playback unconfirmed", "Direct link"]
];
choices($("#phases"), phases, 3);
function updatePhase() {
  const index = Number($("#phases :checked").value);
  $("#phase").textContent = phases[index][0];
  $("#phase-detail").textContent = phases[index][1];
  $("#phase").classList.toggle("sharing", index > 2);
  $("#pending").hidden = index > 1;
}
$("#phases").onchange = updatePhase;
updatePhase();
for (const button of all("[data-resume]")) {
  button.onclick = () => {
    $("#seek").value = button.dataset.resume;
    updateRange($("#seek"));
    showPlayer("film");
    location.hash = "playback/try";
  };
}
window.addEventListener("hashchange", showPage);
showPage();
