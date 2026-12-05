-- BizHawk: load this next to the clean DKC3 (USA, En/Fr) ROM.
-- Only needs a frame tick and writable SNES WRAM, not CPU instruction hooks.
local effect = {}
local clean_sha1 = "D737E90D91DBA8620FD5C2985EB6FF2CDA7F23F9"
-- Bit 0 of the clean ROM's Kong-state table: reject new normal interactions.
local locked = {}
for _, state in ipairs({
    0x00, 0x0D, 0x1A, 0x1B, 0x1E, 0x1F, 0x20, 0x22, 0x32, 0x36, 0x5C, 0x5D,
    0x70, 0x71, 0x72, 0x73, 0x74, 0x75, 0x76, 0x77,
}) do locked[state] = true end

local function count(bcd)
    local hundreds, tens, ones = bcd >> 8, (bcd >> 4) & 15, bcd & 15
    if hundreds > 1 or tens > 9 or ones > 9 then return nil end
    return hundreds * 100 + tens * 10 + ones
end

function effect.new(read, write)
    local previous
    local function reset() previous = nil end
    local function tick(frame, enabled)
        if not enabled then reset(); return false end
        local active, flags = read(0x04F9), read(0x05AF)
        if (active ~= 0x0878 and active ~= 0x08E6) or (flags & 0x2001) ~= 0 then
            reset(); return false
        end
        local bananas = count(read(0x05D3))
        if not bananas then reset(); return false end
        local old = previous
        local level, lives = read(0x00C0), read(0x05D5)
        previous = { frame = frame, level = level, lives = lives, bananas = bananas }
        if not old or old.frame + 1 ~= frame or old.level ~= level then return false end
        local wrapped = old.bananas >= 90 and old.bananas < 100 and bananas <= 30
            and lives == old.lives + 1
        if bananas <= old.bananas and not wrapped then return false end
        local state = read(active + 0x38)
        if state >= 0x78 or locked[state] or (read(active + 0x3A) & 0x0100) ~= 0
           or read(0x00CA) ~= 0 or read(0x17C6) >= 0x23 then return false end
        write(0x17C8, active)
        write(0x17C6, 0x0023) -- native enemy-hit interaction
        return true
    end
    return { tick = tick, reset = reset }
end

if not emu then return effect end
if (gameinfo.getromhash() or ""):upper() ~= clean_sha1 then
    error("Banana Damage needs the clean DKC3 (USA, En/Fr) ROM, not the fatal patch.")
end
local domain = nil
for _, name in ipairs(memory.getmemorydomainlist()) do
    if name == "WRAM" or name == "Work RAM" then domain = name; break end
end
domain = domain or mainmemory.getname()
if memory.getmemorydomainsize(domain) ~= 0x20000 then
    error("Banana Damage needs the SNES's 128 KiB work RAM domain.")
end
local watcher = effect.new(
    function(addr) return memory.read_u16_le(addr, domain) end,
    function(addr, value) memory.write_u16_le(addr, value, domain) end)
local closed = false
local form = forms.newform(245, 75, "DKC3 Atrapalhância", function() closed = true end)
local checked = forms.checkbox(form, "Banana gains deal enemy damage", 8, 10)
local load_hook = event.onloadstate(watcher.reset, "DKC3BananaDamageReset")
event.onexit(function()
    if load_hook then event.unregisterbyid(load_hook); load_hook = nil end
    if not closed then forms.destroy(form) end
end, "DKC3BananaDamageCleanup")
while not closed do
    watcher.tick(emu.framecount(), forms.ischecked(checked) == true)
    emu.frameadvance()
end
if load_hook then event.unregisterbyid(load_hook); load_hook = nil end
