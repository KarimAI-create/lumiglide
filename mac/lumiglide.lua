-- Lumiglide for macOS: smooth-motion control and settings panel, running inside mpv.
-- SPDX-License-Identifier: GPL-2.0-or-later
local utils = require "mp.utils"
local ENGINE = os.getenv("LUMIGLIDE_ENGINE") or "."
local DATA = os.getenv("LUMIGLIDE_DATA") or "."

---------------------------------------------------------------- settings
local opt = { motion = "1", target = "120", quality = "auto", adapt = "1", mask = "40", scene = "50", anime = "0",
              blendcut = "0", crop = "0", glow = "0", maxh = "1080", model = "rife-v4.6_ensembleFalse", gpu = "0" }
local FILE = utils.join_path(DATA, "settings.ini")
do
    local f = io.open(FILE, "r")
    if f then for l in f:lines() do local k, v = l:match("^([^=]+)=(.*)$"); if k then opt[k] = v end end f:close() end
end
local function save()
    local f = io.open(FILE, "w"); if not f then return end
    for k, v in pairs(opt) do f:write(k, "=", tostring(v), "\n") end
    f:close()
end
local function on(k) return opt[k] == "1" end

---------------------------------------------------------------- motion
local L = function(name, engine, quality, cap) return { name = name, engine = engine, quality = quality, cap = cap } end
local LADDER = {
    auto = { L("High", "flow", 3, 1080), L("Good", "flow", 2, 1080), L("Good, 720p", "flow", 2, 720), L("Light", "block", 1, 1080), L("Light, 720p", "block", 1, 720) },
    light = { L("Light", "block", 1, 0), L("Light, 720p", "block", 1, 720) },
    flow = { L("Good", "flow", 2, 0), L("Good, 720p", "flow", 2, 720), L("Light", "block", 1, 0), L("Light, 720p", "block", 1, 720) },
    high = { L("High", "flow", 3, 0), L("Good", "flow", 2, 0), L("Good, 720p", "flow", 2, 720), L("Light", "block", 1, 0), L("Light, 720p", "block", 1, 720) },
    ai = { L("AI", "rife", 2, 0), L("AI, 720p", "rife", 2, 720), L("AI, 540p", "rife", 2, 540), L("Good, 720p", "flow", 2, 720), L("Light, 720p", "block", 1, 720) },
}
local src = { fps = 0, w = 0, h = 0, matrix = "", display = 60 }
local rung, level, compare, loaded, learned = 1, nil, false, false, ""
local grace, bad, last_drops, last_pos, last_time, detecting = 0, 0, 0, 0, 0, false
local status, saving = "", nil
local draw

local function rational(f)
    for _, b in ipairs { 24, 30, 48, 60, 120, 15, 12 } do if math.abs(f - b * 1000 / 1001) < 0.004 then return (b * 1000) .. "/1001" end end
    if math.abs(f - math.floor(f + 0.5)) < 0.004 then return math.floor(f + 0.5) .. "/1" end
    return math.floor(f * 1000 + 0.5) .. "/1000"
end
local function target_fps(t) return t == "x2" and src.fps * 2 or t == "display" and src.display or tonumber(t) or 60 end
-- Extra frames above the screen's own rate would only be thrown away.
local function live() local t = opt.target; if t ~= "display" and target_fps(t) > src.display * 1.02 then return "display" end return t end
local function active(t) return on("motion") and target_fps(t or live()) > src.fps * 1.02 end

local function chain(lv, t, half)
    local c = {}
    if src.crop then c[#c + 1] = { name = "lavfi-crop", label = "crop", params = src.crop } end
    if not active(t) then return c end
    local rate = rational(src.fps)
    c[#c + 1] = { name = "lavfi-fps", label = "even", params = { fps = rate } }
    local cap = tonumber(opt.maxh) or 1080
    if lv.cap > 0 and (cap == 0 or lv.cap < cap) then cap = lv.cap end
    local m = src.matrix:find("^bt.2020") and 9 or src.matrix == "bt.709" and 1 or src.matrix == "bt.601" and 6 or 0
    local ud = table.concat({ "engine=" .. lv.engine, "quality=" .. lv.quality, "maxh=" .. cap, "src=" .. rate,
        "target=" .. (t == "display" and string.format("%.3f", target_fps(t)) or t), "mask=" .. opt.mask, "scene=" .. opt.scene,
        "cut=" .. (on("blendcut") and "blend" or "repeat"), "anime=" .. opt.anime, "gpu=" .. opt.gpu, "model=" .. opt.model,
        "matrix=" .. m, "half=" .. (half and 1 or 0) }, "|")
    c[#c + 1] = { name = "vapoursynth", label = "motion", params = { file = utils.join_path(ENGINE, "smooth.vpy"),
        ["buffered-frames"] = "8", ["concurrent-frames"] = lv.engine == "rife" and "4" or "auto", ["user-data"] = ud } }
    return c
end

local function toast(s) mp.osd_message(s, 2.2) end
local function pick()
    local px = src.w * src.h
    local cls = px >= 1700 * 900 and 1080 or px >= 1100 * 600 and 720 or 480
    learned = string.format("learned_%s_%d_%d", opt.quality, cls, math.floor(target_fps(live()) + 0.5))
    local first = (opt.quality == "auto" and cls == 1080) and 2 or 1
    rung = on("adapt") and tonumber(opt[learned]) or first
    rung = math.max(1, math.min(#LADDER[opt.quality], rung)); level = LADDER[opt.quality][rung]
end
local function apply()
    if not loaded or src.fps <= 0 or detecting then return end
    if not level then pick() end
    mp.set_property_native("vf", chain(level, live(), compare))
    grace, bad = 4, 0
    if draw then draw() end
end
local later
local function reapply() if later then later:kill() end later = mp.add_timeout(0.2, apply) end

local function step_down(why)
    local l = LADDER[opt.quality]
    if rung >= #l then bad = 0; return end
    rung = rung + 1; level = l[rung]; opt[learned] = tostring(rung); save(); apply()
    mp.commandv("seek", "0", "relative+exact")
    toast((why or "Quality lowered to keep up: ") .. level.name)
end

mp.add_periodic_timer(1, function()
    if not loaded or src.fps <= 0 then return end
    local now, pos = mp.get_time(), mp.get_property_number("time-pos", 0)
    local drops, dur = mp.get_property_number("frame-drop-count", 0), mp.get_property_number("duration", 0)
    local lost = math.max(0, drops - last_drops); last_drops = drops
    local dt, speed = now - last_time, mp.get_property_number("speed", 1)
    local pace = (dt > 0.3 and dt < 4) and (pos - last_pos) / dt / math.max(speed, 0.1) or 1
    last_time, last_pos = now, pos
    if pace < 0 or (dur > 0 and pos > dur - 2) then pace = 1 end
    local paused = mp.get_property_bool("pause") or mp.get_property_bool("paused-for-cache")
    if active() and not detecting then
        local found = false
        for _, f in ipairs(mp.get_property_native("vf") or {}) do if f.name == "vapoursynth" then found = true end end
        if not found and grace <= 0 then
            if rung < #LADDER[opt.quality] then step_down("This mode is not available here. Using: ") else status = "Smoothing failed for this video" end
            return
        end
        status = level.name .. " quality" .. (live() ~= opt.target and string.format(", limited by the %d Hz screen", math.floor(src.display + 0.5)) or "")
        if not paused then
            if grace > 0 then grace = grace - 1
            else
                status = status .. (pace < 0.85 and string.format(", running at %d%% speed", pace * 100) or lost > 0 and string.format(", %d dropped", lost) or ", no dropped frames")
                local avs = math.abs(mp.get_property_number("avsync", 0))
                if lost > target_fps(live()) * 0.06 or avs > 0.35 or pace < 0.85 then bad = bad + (pace < 0.6 and 3 or 1) else bad = math.max(0, bad - 1) end
                if bad >= 3 and on("adapt") then step_down() end
            end
        end
    else status = on("motion") and "Already at the chosen rate" or "Smoothing is off" end
    draw()
end)

local function find_bars()
    if not on("crop") then src.crop = nil; apply(); return end
    if not loaded or src.fps <= 0 or detecting then return end
    detecting = true; src.crop = nil
    mp.commandv("vf", "pre", "@bars:lavfi=[cropdetect=limit=24/255:round=4:reset=0]")
    mp.add_timeout(2.5, function()
        local d = mp.get_property_native("vf-metadata/bars") or {}
        detecting = false
        local w, h = tonumber(d["lavfi.cropdetect.w"]), tonumber(d["lavfi.cropdetect.h"])
        if w and h and w >= src.w * 0.5 and h >= src.h * 0.5 and (w < src.w - 8 or h < src.h - 8) then
            src.crop = { w = tostring(w), h = tostring(h), x = d["lavfi.cropdetect.x"], y = d["lavfi.cropdetect.y"] }
        end
        toast(src.crop and "Black bars removed" or "No black bars found"); apply()
    end)
end
local function glow() mp.set_property("border-background", on("glow") and "blur" or "color"); mp.set_property("background-blur-radius", "60") end

mp.register_event("start-file", function() loaded = false; src.crop = nil; src.fps = 0; mp.set_property_native("vf", {}) end)
mp.register_event("file-loaded", function()
    local tries = 0
    local function ready()
        local v = mp.get_property_native("video-params")
        if not v or not v.w then tries = tries + 1; if tries < 40 and mp.get_property_native("vid") then mp.add_timeout(0.1, ready) end return end
        local t = mp.get_property_native("current-tracks/video") or {}
        if t.image or t.albumart then return end
        local f = mp.get_property_number("container-fps", 0)
        src.fps = (f >= 5 and f <= 300) and f or 30
        src.w, src.h, src.matrix = v.w, v.h, v.colormatrix or ""
        loaded = true; pick(); apply(); if on("crop") then find_bars() end
    end
    ready()
end)
mp.observe_property("display-fps", "number", function(_, f)
    if f and f > 20 and math.abs(f - src.display) > 0.5 then
        local was = live(); src.display = f
        if loaded and (live() ~= was or was == "display") then pick(); reapply() end
    end
end)

---------------------------------------------------------------- save a smooth copy
local function export()
    if saving then mp.abort_async_command(saving); return end
    local path = mp.get_property("path", "")
    local info = utils.file_info(path)
    if not loaded or not info or not info.is_file then toast("Only files on this Mac can be saved as a smooth copy"); return end
    if not active(opt.target) then toast("This video is already at the chosen rate"); return end
    local dir, name = utils.split_path(path)
    local base = utils.join_path(dir, (name:gsub("%.[^.]+$", ""))) .. " " .. math.floor(target_fps(opt.target) + 0.5) .. "fps"
    local out, n = base .. ".mp4", 1
    while utils.file_info(out) do n = n + 1; out = base .. " " .. n .. ".mp4" end
    local part = out:gsub("%.mp4$", ".part.mp4")
    local q = {}
    for _, f in ipairs(chain(LADDER[opt.quality][1], opt.target, false)) do
        local ps = {}
        for k, v in pairs(f.params) do ps[#ps + 1] = k .. "=%" .. #v .. "%" .. v end
        q[#q + 1] = "@" .. f.label .. ":" .. f.name .. "=" .. table.concat(ps, ":")
    end
    local encoders = { { "h264_videotoolbox", "b=14M" }, { "libx264", "preset=veryfast,crf=18" } }
    mp.set_property_bool("pause", true)
    local function try(i)
        toast("Saving a smooth copy. This runs in the background.")
        saving = mp.command_native_async({ name = "subprocess", playback_only = false, capture_stdout = true, capture_stderr = true, capture_size = 65536, args = {
            os.getenv("LUMIGLIDE_MPV") or "mpv", "--no-config", "--load-scripts=no", "--msg-level=all=error", "--no-input-terminal", path, "--o=" .. part, "--vf=" .. table.concat(q, ","),
            "--ovc=" .. encoders[i][1], "--ovcopts=" .. encoders[i][2], "--oac=aac", "--oacopts=b=256k", "--sid=no", "--hwdec=auto-copy-safe" } },
            function(ok, r)
                saving = nil
                local log = r and ((r.stdout or "") .. (r.stderr or "")) or ""
                local info2 = utils.file_info(part)
                if ok and r.status == 0 and info2 and info2.size > 1000 and not log:find("vapoursynth") then
                    os.rename(part, out); local _, o = utils.split_path(out); mp.osd_message("Saved " .. o, 5)
                else
                    os.remove(part)
                    if r and r.killed_by_us then toast("Saving cancelled")
                    elseif i < #encoders then try(i + 1); return
                    else mp.msg.error(log); mp.osd_message("Could not save the copy", 5) end
                end
                draw()
            end)
        draw()
    end
    try(1)
end

---------------------------------------------------------------- opening things
local function open_file()
    mp.command_native_async({ name = "subprocess", playback_only = false, capture_stdout = true, args = { "osascript", "-e", 'POSIX path of (choose file with prompt "Open a video")' } },
        function(_, r) local f = r and r.stdout and r.stdout:gsub("%s+$", "") or ""; if f ~= "" then mp.commandv("loadfile", f); mp.set_property_bool("pause", false) end end)
end
local function open_link()
    local ok, input = pcall(require, "mp.input"); if not ok then return end
    input.get({ prompt = "Paste a video link:", submit = function(t) input.terminate(); t = t:gsub("^%s+", ""):gsub("%s+$", ""); if t ~= "" then mp.commandv("loadfile", t); mp.set_property_bool("pause", false) end end })
end

---------------------------------------------------------------- panel
-- Colours are written BGR, as subtitles expect.
local BG, RAISE, LINE, TEXT, MUTE, ACC, INK = "1F1B17", "2B2620", "4A4239", "EDEAE6", "ABA298", "54B4FF", "0A1217"
local ov = mp.create_osd_overlay("ass-events")
local open, zones, hover, bound, tab_shown, scale = opt.panel == "1", {}, nil, false, 0, 1

local function esc(s) return (tostring(s):gsub("\\", "\\\239\187\191"):gsub("{", "\\{")) end
local function box(x, y, w, h, r, col, alpha)
    r = math.min(r, w / 2, h / 2); local k = r * 0.4477
    local function p(...) local t = { ... }; for i, v in ipairs(t) do t[i] = string.format("%.1f", v) end return table.concat(t, " ") end
    return string.format("{\\an7\\pos(%.1f,%.1f)\\bord0\\shad0\\1c&H%s&\\1a&H%s&\\p1}m %s l %s b %s l %s b %s l %s b %s l %s b %s{\\p0}", x, y, col, alpha or "00",
        p(r, 0), p(w - r, 0), p(w - k, 0, w, k, w, r), p(w, h - r), p(w, h - k, w - k, h, w - r, h), p(r, h), p(k, h, 0, h - k, 0, h - r), p(0, r), p(0, k, k, 0, r, 0))
end
local function text(x, y, s, size, col, an, bold)
    return string.format("{\\an%d\\pos(%.1f,%.1f)\\bord0\\shad0\\fnHelvetica Neue\\fs%.1f\\b%d\\1c&H%s&\\q2}%s", an or 4, x, y, size, bold and 1 or 0, col or TEXT, esc(s))
end

local function set(k, v) opt[k] = v; save() end
local function toggle(k, f) return function() set(k, on(k) and "0" or "1"); if f then f() else reapply() end draw() end end
local function choose(k, v) return function()
    if k == "quality" then for key in pairs(opt) do if key:find("^learned_" .. v .. "_") then opt[key] = nil end end end
    set(k, v); pick(); reapply(); draw()
end end

function draw()
    local W, H = mp.get_osd_size(); if not W or W < 10 then return end
    scale = math.max(1, mp.get_property_number("display-hidpi-scale", 1))
    local s = math.min(scale, H / 560)
    ov.res_x, ov.res_y = W, H; zones = {}
    local e = {}
    local function add(x) e[#e + 1] = x end
    local function zone(x, y, w, h, f, id) zones[#zones + 1] = { x, y, x + w, y + h, f, id } end
    local rate = loaded and (active() and string.format("%.4g to %.4g fps", src.fps, target_fps(live())) or string.format("%.4g fps", src.fps)) or "No video"
    if open or tab_shown > mp.get_time() then
        local w = 128 * s; add(box(W - w - 14 * s, 14 * s, w, 32 * s, 8 * s, hover == "tab" and LINE or RAISE, "18"))
        add(text(W - w / 2 - 14 * s, 30 * s, open and "Close settings" or "Motion settings", 14 * s, TEXT, 5)); zone(W - w - 14 * s, 14 * s, w, 32 * s, function() open = not open; set("panel", open and "1" or "0"); draw() end, "tab")
    end
    if open then
        local pw, px, y = 300 * s, W - 314 * s, 54 * s
        local x, iw = px + 16 * s, pw - 32 * s
        local rows = {}
        local function r(z) rows[#rows + 1] = z end
        local top = y; y = y + 14 * s
        local function head(t) y = y + 8 * s; r(text(x, y + 7 * s, t, 13.5 * s, TEXT, 4, true)); y = y + 19 * s end
        local function switch(t, state, f, id)
            r(text(x, y + 10 * s, t, 14 * s)); local sw = 32 * s
            r(box(x + iw - sw, y + 1 * s, sw, 18 * s, 9 * s, state and ACC or LINE)); r(box(state and x + iw - 16 * s or x + iw - sw + 3 * s, y + 3.5 * s, 13 * s, 13 * s, 7 * s, state and INK or TEXT))
            zone(x, y - 2 * s, iw, 24 * s, f, id); y = y + 25 * s
        end
        local function seg(k, items)
            local w = iw / #items; r(box(x, y, iw, 28 * s, 7 * s, RAISE))
            for i, it in ipairs(items) do
                local sel, id = opt[k] == it[1], k .. it[1]
                if sel or hover == id then r(box(x + (i - 1) * w + 2 * s, y + 2 * s, w - 4 * s, 24 * s, 6 * s, sel and ACC or LINE)) end
                r(text(x + (i - 0.5) * w, y + 14 * s, it[2], 13 * s, sel and INK or TEXT, 5, sel)); zone(x + (i - 1) * w, y, w, 28 * s, choose(k, it[1]), id)
            end
            y = y + 32 * s
        end
        local function slider(t, k)
            r(text(x, y + 8 * s, t, 14 * s)); r(text(x + iw, y + 8 * s, opt[k] .. "%", 13 * s, MUTE, 6)); y = y + 19 * s
            local v = tonumber(opt[k]) / 100
            r(box(x, y + 5 * s, iw, 4 * s, 2 * s, LINE)); r(box(x, y + 5 * s, math.max(4 * s, iw * v), 4 * s, 2 * s, ACC)); r(box(x + (iw - 13 * s) * v, y + 0.5 * s, 13 * s, 13 * s, 7 * s, "FFFFFF"))
            zone(x, y - 5 * s, iw, 24 * s, function(mx) set(k, tostring(math.floor(math.max(0, math.min(1, (mx - x) / iw)) * 20 + 0.5) * 5)); reapply(); draw() end, k); y = y + 22 * s
        end
        switch("Smooth motion", on("motion"), toggle("motion", function() apply() end), "motion")
        r(box(x, y, iw, 46 * s, 7 * s, RAISE)); r(text(x + 10 * s, y + 15 * s, rate, 17 * s, TEXT, 4, true)); r(text(x + 10 * s, y + 34 * s, loaded and status or "Drop a video on the window", 11.5 * s, MUTE)); y = y + 50 * s
        head("Frame rate"); seg("target", { { "60", "60" }, { "120", "120" }, { "display", "Screen" }, { "x2", "Double" } })
        head("Quality"); seg("quality", { { "auto", "Auto" }, { "light", "Light" }, { "flow", "Good" }, { "high", "High" }, { "ai", "AI" } }); y = y + 4 * s
        switch("Lower quality if frames drop", on("adapt"), toggle("adapt"), "adapt")
        switch("Compare: original on the left", compare, function() compare = not compare; apply() end, "compare")
        slider("Hide artifacts", "mask"); slider("Scene cut sensitivity", "scene")
        switch("Tune for animation", on("anime"), toggle("anime"), "anime")
        switch("Remove black bars", on("crop"), toggle("crop", find_bars), "crop")
        switch("Glow around the picture", on("glow"), toggle("glow", glow), "glow")
        y = y + 4 * s
        local bw = (iw - 12 * s) / 3
        for i, b in ipairs { { "Open file", open_file }, { "Open link", open_link }, { saving and "Cancel save" or "Save copy", export } } do
            local bx = x + (i - 1) * (bw + 6 * s); r(box(bx, y, bw, 28 * s, 7 * s, hover == b[1] and LINE or RAISE)); r(text(bx + bw / 2, y + 14 * s, b[1], 13 * s, TEXT, 5)); zone(bx, y, bw, 28 * s, b[2], b[1])
        end
        y = y + 40 * s
        add(box(px, top, pw, y - top, 12 * s, BG, "10")); for _, z in ipairs(rows) do add(z) end
        zones[#zones + 1] = { px, top, px + pw, y, function() end, "panel" }
    end
    ov.data = table.concat(e, "\n"); ov:update()
end

local function hit(x, y) for _, z in ipairs(zones) do if x >= z[1] and x <= z[3] and y >= z[2] and y <= z[4] then return z end end end
local function press(t)
    local m = mp.get_property_native("mouse-pos") or {}; local z = hit(m.x or -1, m.y or -1)
    if z and (t.event == "down" or t.event == "press") then z[5](m.x) end
end
local function bind(yes)
    if yes == bound then return end; bound = yes
    if yes then mp.add_forced_key_binding("MBTN_LEFT", "lg-press", press, { complex = true }); mp.add_forced_key_binding("MBTN_LEFT_DBL", "lg-dbl", function() end)
    else mp.remove_key_binding("lg-press"); mp.remove_key_binding("lg-dbl") end
end
mp.observe_property("mouse-pos", "native", function(_, m)
    if not m then return end
    local shown = tab_shown > mp.get_time(); tab_shown = mp.get_time() + 2.5
    if not shown and not open then draw(); mp.add_timeout(2.6, function() if not open then draw() end end) end
    local z = m.hover and hit(m.x, m.y); bind(z and true or false)
    local id = z and z[6] or nil; if id ~= hover then hover = id; draw() end
end)
mp.observe_property("osd-dimensions", "native", function() draw() end)

for key, f in pairs {
    p = function() open = not open; set("panel", open and "1" or "0"); draw() end,
    i = function() set("motion", on("motion") and "0" or "1"); apply(); toast("Smooth motion " .. (on("motion") and "on" or "off")) end,
    c = function() compare = not compare; apply() end,
    ["Meta+o"] = open_file, ["Ctrl+o"] = open_file, ["Meta+l"] = open_link, ["Ctrl+l"] = open_link,
} do mp.add_forced_key_binding(key, "lg-key-" .. key:gsub("%W", ""), f) end
glow()
