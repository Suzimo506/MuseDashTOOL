"use strict";
const $ = selector => document.querySelector(selector);
const pick = $("#file"), drop = $("#drop"), submit = $("#submit"), replace = $("#replace");
const message = $("#status"), progress = $("progress"), video = $("video");
const session = location.hostname === "127.0.0.1" && /^#[A-F0-9]{48}$/.test(location.hash)
  ? location.hash.slice(1) : history.state?.uploadSession;
if (session) {
  history.replaceState({uploadSession:session}, "", "/");
  document.title = "本地上传 · 喵斯兔专区";
}
let busy = false, selected = null;
const urls = [], players = [];
function status(text, error = false) {
  message.classList.toggle("error", error);
  message.textContent = text;
}
function lock(value) {
  busy = value;
  $("#logout").disabled = value;
  $("#choose").disabled = replace.disabled = submit.disabled = value;
}
function source(blob) {
  const url = URL.createObjectURL(blob);
  urls.push(url);
  return url;
}
function pauseOthers(current) {
  for (const player of players) if (player !== current) player.pause();
}
function reset() {
  selected = null;
  for (const player of players.splice(0)) {
    player.pause();
    player.removeAttribute("src");
    player.load();
  }
  urls.splice(0).forEach(url => URL.revokeObjectURL(url));
  $("#cover").removeAttribute("src");
  $("#tracks").replaceChildren();
  $("#sheets").replaceChildren();
  $("#preview").hidden = video.hidden = progress.hidden = true;
  $(".inside").hidden = false;
  $("main").classList.remove("review");
  $("#stage").textContent = "确认谱面";
  submit.textContent = "确认上传";
  replace.textContent = "重新选择";
  submit.hidden = false;
}
function time(value) {
  if (!Number.isFinite(value)) return "--:--";
  return Math.floor(value / 60) + ":" + String(Math.floor(value % 60)).padStart(2,"0");
}
function audioRow(label,blob) {
  const line = document.createElement("div");
  line.className = "media-line";
  const name = document.createElement("b"), stamp = document.createElement("span");
  name.textContent = label;
  $("#tracks").append(line);
  line.append(name);
  if (!blob) {
    stamp.textContent = "未附带";
    line.append(stamp);
    return;
  }
  const player = new Audio(), play = document.createElement("button"), seek = document.createElement("input");
  players.push(player);
  play.className = "play";
  seek.type = "range";
  seek.min = seek.value = 0;
  seek.step = 0.1;
  seek.setAttribute("aria-label", label + " 播放进度");
  line.append(play,seek,stamp);
  function update() {
    play.classList.toggle("playing",!player.paused);
    play.setAttribute("aria-label",(player.paused ? "播放 " : "暂停 ") + label);
    seek.max = Number.isFinite(player.duration) ? player.duration : 1;
    seek.value = player.currentTime;
    stamp.textContent = time(player.currentTime) + " / " + time(player.duration);
  }
  player.onloadedmetadata = player.ontimeupdate = player.onpause = update;
  player.onplay = () => {pauseOthers(player); update();};
  player.onerror = () => {
    line.replaceChildren(name,stamp);
    stamp.textContent = "浏览器无法播放 · " + blob.type.split("/")[1].toUpperCase();
  };
  play.onclick = () => player.paused ? player.play().catch(()=>{}) : player.pause();
  seek.oninput = () => { if (Number.isFinite(player.duration)) player.currentTime = +seek.value; };
  player.preload = "metadata";
  player.src = source(blob);
  update();
}
function show(file, chart) {
  $("#song").textContent = chart.title;
  $("#artist").textContent = chart.artist;
  $("#timing").hidden = !chart.timing;
  $("#bpm").textContent = "BPM " + (Number(chart.bpm) || chart.bpm);
  $("#cover").src = source(chart.cover);
  $("#name").textContent = file.name;
  $("#size").textContent = (file.size/1048576).toFixed(2) + " MB · 仅本地预览";
  for (const sheet of chart.sheets) {
    const row = $("#sheets").insertRow();
    const level = row.insertCell();
    level.textContent = sheet.level && sheet.level !== "0" ? "★ " + sheet.level : "未设定";
    if (chart.sheets.length > 1 && sheet.timing) {
      const badge = document.createElement("small");
      badge.textContent = "Timing";
      level.append(badge);
    }
    row.insertCell().textContent = sheet.charter;
    row.insertCell().textContent = sheet.notes.toLocaleString("zh-CN");
  }
  audioRow("DEMO",chart.demo);
  for (const track of chart.tracks) audioRow(track.label,track.blob);
  const info = $("#video-info");
  info.textContent = chart.video ? "MP4 · " + (chart.video.size/1048576).toFixed(2) + " MB" : "未附带";
  if (chart.video) {
    players.push(video);
    video.hidden = false;
    video.onplay = () => pauseOthers(video);
    video.onloadedmetadata = () => {
      info.textContent = "MP4 · " + video.videoWidth + " × " + video.videoHeight + " · " + time(video.duration);
    };
    video.onerror = () => { video.hidden = true; info.textContent = "包含 MP4，浏览器无法播放"; };
    video.src = source(chart.video);
  }
  $("main").classList.add("review");
  $(".inside").hidden = true;
  $("#preview").hidden = false;
  $("#stage").focus({preventScroll:true});
  if (chart.timing || canUploadStandard) {
    selected = file;
    status(session ? "确认上传时，请保持喵斯兔运行" : "");
  } else {
    submit.hidden = true;
    status("未检测到可选难度中的有效 Timing，请重新选择谱面",true);
  }
}
async function select(files) {
  if (!grant) return;
  if (busy || !files.length) return;
  const file = files[0];
  reset();
  if (files.length !== 1 || !/\.mdm$/i.test(file.name))
    return status("一次只能选择一张 .mdm 谱面",true);
  if (!file.size || file.size > 50*1024*1024) return status("文件为空或超过 50 MB",true);
  lock(true);
  status("正在本地读取谱面…");
  try {
    const chart = await readMdm(file);
    if (!chart.timing) await refreshPermission();
    if (grant) show(file,chart);
  } catch (e) {
    reset();
    status(e.constructor === Error ? e.message : "无法读取这张谱面，请检查文件是否完整",true);
  } finally { lock(false); }
}
const email = $("#email"), code = $("#code"), send = $("#send"), login = $("#login");
const naming = $("#naming"), username = $("#username"), ack = $("#ack");
let ticket = "", grant = "", expires = 0, cooldown = 0, verifying = false;
let canUploadStandard = false;
function setPermission(allowed) {
  canUploadStandard = allowed === true;
  $("#timing-only").hidden = $("#timing-notice").hidden = canUploadStandard;
  $("#standard-access").hidden = !canUploadStandard;
}
async function refreshPermission() {
  const current = grant;
  const result = await mail("permissions", {}, current);
  if (current && grant === current) setPermission(result.canUploadStandard);
}
function updateLogin() {
  const remaining = Math.max(0, Math.ceil((cooldown - Date.now()) / 1000));
  send.disabled = verifying || remaining > 0;
  send.textContent = remaining ? remaining + " 秒后重发" : ticket ? "重新发送" : "获取验证码";
  email.disabled = code.disabled = $("#signin").disabled = verifying;
}
async function mail(action, body, token = "") {
  if (!session) throw new Error("请从喵斯兔专区重新打开上传页");
  const headers = {"Content-Type":"application/json","X-Mdt-Session":session};
  if (token) headers["X-Zone-Upload"] = token;
  const response = await fetch("api/mail/" + action, {method:"POST",headers,body:JSON.stringify(body)});
  const data = await response.json();
  if (!response.ok) {
    if (["username","permissions"].includes(action) && response.status === 403) signOut();
    throw new Error(data.error || "登录服务暂不可用");
  }
  return data;
}
function signOut(reason = "") {
  grant = ticket = ""; expires = 0;
  setPermission(false);
  reset();
  drop.hidden = $("#user").hidden = naming.hidden = true;
  username.value = "";
  ack.checked = false;
  login.hidden = false;
  $("#identity").textContent = "";
  email.value = code.value = "";
  updateLogin();
  status(reason, !!reason);
}
function showAccount(name) {
  $("#identity").textContent = name || "已登录 · 待设置用户名";
  login.hidden = true;
  $("#user").hidden = false;
  naming.hidden = !!name;
  drop.hidden = !name;
  status("");
  (name ? $("#choose") : username).focus();
}
function acceptLogin(data) {
  if (!data.grant || !data.expires || data.expires*1000 <= Date.now()) throw new Error("登录已过期，请重试");
  grant = data.grant; expires = data.expires*1000;
  ticket = email.value = code.value = "";
  setPermission(data.canUploadStandard);
  showAccount(data.username);
}
username.oninput = () => { ack.checked = false; status(""); };
naming.onsubmit = async e => {
  e.preventDefault();
  if (busy || !grant || !ack.checked) return;
  const name = username.value.trim().normalize("NFKC");
  if (name !== username.value) {
    username.value = name; ack.checked = false;
    return status("已整理空格或全角字符，请重新确认用户名。");
  }
  lock(true);
  username.disabled = ack.disabled = $("#saveName").disabled = true;
  try {
    const data = await mail("username",{username:name,confirmed:true},grant);
    setPermission(data.canUploadStandard);
    showAccount(data.username);
  } catch (err) {
    status(err.constructor===Error ? err.message : "连接失败，请重新打开上传页",true);
  } finally {
    username.disabled = ack.disabled = $("#saveName").disabled = false;
    lock(false);
  }
};
email.oninput = () => { ticket = code.value = ""; status(""); };
send.onclick = async () => {
  if (verifying || !email.reportValidity() || Date.now()<cooldown) return;
  verifying = true; updateLogin(); status("正在发送验证码…");
  try {
    const data = await mail("send", {email:email.value.trim()});
    ticket = data.ticket; code.value = ""; cooldown = Date.now()+60000;
    status("验证码已发送，请在 5 分钟内输入。");
  } catch (e) { status(e.constructor===Error ? e.message : "连接失败，请从喵斯兔重新打开上传页",true); }
  finally { verifying = false; updateLogin(); if (ticket) code.focus(); }
};
login.onsubmit = async e => {
  e.preventDefault();
  if (verifying) return;
  if (!ticket) return status("请先获取验证码",true);
  verifying = true; updateLogin(); status("正在登录…");
  try {
    const data = await mail("verify", {ticket,code:code.value,remember:$("#remember").checked});
    acceptLogin(data);
  } catch (err) { status(err.constructor===Error ? err.message : "登录失败，请重新打开上传页",true); }
  finally { verifying = false; updateLogin(); }
};
$("#logout").onclick = async () => {
  if (busy) return;
  const previous = grant;
  signOut();
  try { await mail("logout", {}, previous); }
  catch { status("本地已退出，服务端会话将自动过期"); }
};
setInterval(() => {
  if (!busy && grant && expires<=Date.now()) signOut("登录已过期，请重新登录");
  if (!login.hidden) updateLogin();
},1000);

function upload() {
  if (busy || !selected) return;
  if (!grant || expires<=Date.now()) return signOut("请重新登录");
  const file = selected;
  pauseOthers();
  lock(true);
  progress.hidden = false;
  progress.value = 0;
  status("");
  submit.textContent = "上传中…";
  $("#size").textContent = "正在上传，请保持页面打开";
  const xhr = new XMLHttpRequest();
  xhr.open("POST", "api/upload");
  xhr.timeout = 150000;
  xhr.responseType = "json";
  if (session) xhr.setRequestHeader("X-Mdt-Session",session);
  xhr.setRequestHeader("X-Zone-Upload",grant);
  xhr.setRequestHeader("Content-Type","application/octet-stream");
  xhr.setRequestHeader("X-Mdm-Name",encodeURIComponent(file.name));
  xhr.upload.onprogress = e => {
    if (e.lengthComputable) progress.value = 100 * e.loaded / e.total;
    if (progress.value === 100) progress.removeAttribute("value");
  };
  xhr.onloadend = () => {
    lock(false);
    progress.hidden = true;
    const trace = xhr.getResponseHeader("X-Request-Id");
    const ref = trace ? " · 请求编号 " + trace : "";
    if (xhr.status === 403) return signOut((xhr.response?.error || "请重新登录") + ref);
    if (xhr.status === 201 && typeof xhr.response?.title === "string") {
      selected = null;
      $("#stage").textContent = "上传成功";
      $("#size").textContent = "已发布至喵斯兔专区";
      submit.hidden = true;
      replace.textContent = "继续上传";
      status(xhr.response.warning ? xhr.response.warning + ref : "已收录《" + xhr.response.title + "》" + ref);
    } else {
      $("#size").textContent = "未确认上传成功";
      submit.textContent = "重新上传";
      const fallback = session && !xhr.status ? "本地连接已断开，请从喵斯兔重新打开上传页" : "连接失败，请稍后重试";
      status((xhr.response?.error || fallback) + ref,true);
    }
  };
  xhr.send(file);
}
submit.onclick = upload;
$("#choose").onclick = replace.onclick = () => pick.click();
$(".sponsor").onclick = () => { $("#sponsor-help").hidden = false; };
pick.onchange = () => { select(pick.files); pick.value = ""; };
for (const event of ["dragover","drop"]) window.addEventListener(event,e=>e.preventDefault());
drop.ondragover = () => { if (!busy) drop.classList.add("over"); };
drop.ondragleave = e => { if (!drop.contains(e.relatedTarget)) drop.classList.remove("over"); };
drop.ondrop = e => { drop.classList.remove("over"); select(e.dataTransfer.files); };
if (session) {
  verifying = true; updateLogin();
  mail("session",{}).then(async data => {
    if (!data.grant) return;
    acceptLogin(data);
    try { await refreshPermission(); }
    catch (e) { status(grant ? "暂时无法读取权限，选择普通谱时会重试" : e.message,true); }
  })
    .catch(() => status("无法恢复登录，请从喵斯兔重新打开上传页。",true))
    .finally(() => { verifying = false; updateLogin(); });
}

// 客户端退出后，同步当前页面。只查询本机，不向远端轮询或切换到另一账号。
let checking = false;
async function checkLocalSession() {
  if (!session || !grant || busy || verifying || checking || document.hidden) return;
  const current = grant;
  checking = true;
  try {
    const data = await mail("session", {});
    if (!busy && grant === current && data.grant !== current) signOut("已退出登录");
  } catch {
    if (!busy && grant === current) signOut("本机连接已断开，请重新打开上传页");
  } finally { checking = false; }
}
window.addEventListener("focus", checkLocalSession);
document.addEventListener("visibilitychange", checkLocalSession);
setInterval(checkLocalSession, 5000);
