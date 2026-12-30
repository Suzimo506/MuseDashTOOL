"use strict";

// 只读取根目录中用于预览的文件，不把谱面解压到磁盘。
const readMdm = (() => {
  const MiB = 1024 * 1024;
  const decoder = new TextDecoder("utf-8", { fatal: true });
  const check = (condition, message = "谱面包损坏或格式不受支持") => {
    if (!condition) throw new Error(message);
  };
  const types = { ogg:"audio/ogg", mp3:"audio/mpeg", wav:"audio/wav", flac:"audio/flac",
    png:"image/png", jpg:"image/jpeg", jpeg:"image/jpeg", gif:"image/gif", webp:"image/webp", mp4:"video/mp4" };

  async function directory(file) {
    const bytes = new Uint8Array(await file.arrayBuffer());
    const view = new DataView(bytes.buffer);
    const u16 = p => view.getUint16(p, true);
    const u32 = p => view.getUint32(p, true);
    const end = bytes.length - 22;
    check(end > 0 && u32(0) === 0x04034b50 && u32(end) === 0x06054b50 && !u16(end+20));
    const count = u16(end+10);
    let pos = u32(end+16), total = 0;
    const start = pos;
    check(count > 0 && count <= 32 && end - pos === u32(end+12) && end - pos <= 65536);
    const entries = new Map();
    for (let i = 0; i < count; i++) {
      check(pos+46 <= end && u32(pos) === 0x02014b50 && !(u16(pos+8) & 1));
      const method = u16(pos+10), packed = u32(pos+20), size = u32(pos+24);
      const offset = u32(pos+42), length = u16(pos+28);
      const name = decoder.decode(bytes.subarray(pos+46, pos+46+length)).toLowerCase();
      pos += 46 + length + u16(pos+30) + u16(pos+32);
      check(/^(?:info\.json|map[1-5]\.(?:bms|talk)|mdt-map[1-5]-keyframes\.json|(?:demo|music[1-5]?)\.(?:ogg|mp3|flac|wav)|cover\.(?:png|jpe?g|gif|webp)|cinema\.json|video\.mp4)$/.test(name),
        "谱面内含不支持的文件：" + name.slice(0,70));
      check(!entries.has(name) && (method === 0 || method === 8) && size && size <= packed * 300);
      total += size;
      const limit = name === "info.json" ? 131072 : /\.(bms|talk|json)$/.test(name) ? 3*MiB : 50*MiB;
      check(total <= 64*MiB && size <= limit, "解压后的文件过大");
      check(offset+30 <= start && u32(offset) === 0x04034b50 && u16(offset+8) === method);
      const from = offset + 30 + u16(offset+26) + u16(offset+28);
      check(from+packed <= start && decoder.decode(bytes.subarray(offset+30,offset+30+u16(offset+26))).toLowerCase() === name);
      entries.set(name, async () => {
        const data = bytes.subarray(from,from+packed);
        if (!method) { check(size === packed); return data; }
        const stream = new Blob([data]).stream().pipeThrough(new DecompressionStream("deflate-raw"));
        const reader = stream.getReader(), result = new Uint8Array(size);
        let used = 0;
        try {
          while (true) {
            const {done,value} = await reader.read();
            if (done) break;
            check(used + value.length <= size);
            result.set(value,used);
            used += value.length;
          }
        } finally { await reader.cancel(); }
        check(used === size);
        return result;
      });
    }
    check(pos === end);
    return entries;
  }

  function inspectBms(text) {
    const rates = new Map();
    let notes = 0, bpm = 0;
    const lines = text.split(/\r\n?|\n/);
    check(lines.length <= 60001, "谱面行数过多");
    for (const raw of lines) {
      const line = raw.trim();
      check(line.length <= 65536, "谱面行过长");
      if (line.startsWith("#BPM ")) bpm = Number(line.slice(5));
      if (/^#BMD_TRACK\s/i.test(line)) {
        const fields = line.split(/\s+/);
        const [,measure,at,kind,rate,channel,layer="1"] = fields;
        if (kind !== "timing" && kind !== "scene") continue;
        const [num,den] = at.split("/").map(Number);
        check(fields.length <= 7 && /^\d{1,3}$/.test(measure) && /^\d{1,10}\/\d{1,10}$/.test(at) &&
              num < den && den <= 2147483647 && (channel === "15" || channel === "18") &&
              /^\d{1,3}$/.test(layer) && +layer >= 1 && +layer <= 256 &&
              /^[+-]?(?:\d+\.?\d*|\.\d+)(?:[eE][+-]?\d+)?$/.test(rate) && Math.abs(+rate) <= 9999,
              "Timing 参数无效");
        rates.set([kind,+layer,+measure,num/den].join("/"),Number(rate));
      }
      if (!/^#\d{3}[135D][1-4]:(?:[0-9A-Z]{2})+$/.test(line)) continue;
      for (let i = 7; i < line.length; i += 2)
        if (/^(?:0[1-9A-J]|1[1-8]|2[0-3]|3[0-9A-I]|4[0-2])$/.test(line.slice(i,i+2))) notes++;
    }
    check(bpm > 0 && bpm <= 10000 && notes > 0 && notes <= 100000, "缺少有效 BPM 或 Note，或数量超限");
    return { notes, bpm, timing:[...rates.values()].some(x => x !== 1) };
  }

  return async file => {
    const entries = await directory(file);
    const names = [...entries.keys()].sort();
    const find = prefix => names.find(name => name.startsWith(prefix + "."));
    check(find("info") && find("cover") && find("music"), "缺少 info.json、封面或主音频");
    const info = JSON.parse(decoder.decode(await entries.get("info.json")()));
    check(info?.name && info.author, "请填写曲名和曲师");
    const sheets = [];
    for (const name of names.filter(x=>/^map[1-5]\.bms$/.test(x))) {
      const slot = name[3], level = String(info["difficulty"+slot] ?? "").trim();
      const sheet = inspectBms(decoder.decode(await entries.get(name)()));
      sheets.push({slot,level,charter:info["levelDesigner"+slot] || info.levelDesigner || "未填写",...sheet});
    }
    check(sheets.length, "未找到 map1–5.bms");
    check(sheets.some(s=>s.level && s.level !== "0"), "谱面至少需要一个可选难度");
    async function media(name) {
      if (!name) return null;
      const data = await entries.get(name)();
      return new Blob([data],{type:types[name.split(".")[1]]});
    }
    const tracks = [];
    for (const name of names.filter(n=>/^music[1-5]?\./.test(n)))
      tracks.push({label:name.startsWith("music.") ? "BGM" : "BGM "+name[5], blob:await media(name)});
    return {title:info.name, artist:info.author, bpm:info.bpm || sheets[0].bpm, sheets, tracks,
      timing:sheets.some(s=>s.timing && s.level && s.level !== "0"),
      demo:await media(find("demo")), cover:await media(find("cover")), video:await media(find("video"))};
  };
})();
