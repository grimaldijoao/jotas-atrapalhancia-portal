-- BizHawk 2.9.1+ / BSNES. Load alongside the clean USA (En,Fr) ROM.
-- The effect starts off. Closing the form disables it; reopening the script resets it.
local effect = {}
effect.pickups = { 0xB7EC9B, 0xBBCFFF, 0xBBD03F }
local clean_sha1 = "D737E90D91DBA8620FD5C2985EB6FF2CDA7F23F9"

function effect.on_pickup(read, write, rom)
    local kong = read(0x04F9)
    if kong ~= 0x0878 and kong ~= 0x08E6 then return false end
    local flags, state = read(0x05AF), read(kong + 0x38)
    if (flags & 0x2001) ~= 0 or state >= 0x78 then return false end
    -- Same rejection as the ROM's interaction queue, plus collision invulnerability.
    if (rom(0x38A193 + 4 * state) & 1) ~= 0 or
       (read(kong + 0x3A) & 0x0100) ~= 0 or
       read(0x00CA) ~= 0 or read(0x17C6) >= 0x23 then return false end
    write(0x17C8, kong) -- the hit targets the current leader, as in a collision
    write(0x17C6, 0x0023)
    return true
end

-- The headless fixture uses the same handler without BizHawk's GUI.
if not emu then return effect end
if (gameinfo.getromhash() or ""):upper() ~= clean_sha1 then
    error("Banana Damage needs the clean DKC3 (USA, En,Fr) ROM, not the fatal patch.")
end

local closed = false
local form = forms.newform(250, 75, "DKC3 Atrapalhância", function() closed = true end)
local checked = forms.checkbox(form, "Yellow bananas deal enemy damage", 8, 10)
local callbacks = {}
local function detach()
    for _, id in ipairs(callbacks) do event.unregisterbyid(id) end
    callbacks = {}
end
local function cleanup()
    detach()
    if not closed then forms.destroy(form) end
end
local function read(addr) return memory.read_u16_le(addr, "WRAM") end
local function write(addr, value) memory.write_u16_le(addr, value, "WRAM") end
local state_flags = {}
for state = 0, 0x77 do
    local addr = 0x38A193 + 4 * state
    state_flags[addr] = memory.read_u8(0xC00000 + addr, "System Bus")
end
local function rom(addr) return state_flags[addr] end
local function pickup() effect.on_pickup(read, write, rom) end
local function attach()
    for i, addr in ipairs(effect.pickups) do
        local id = event.on_bus_exec(pickup, addr, "DKC3BananaDamage" .. i, "System Bus")
        if not id or id == "00000000-0000-0000-0000-000000000000" then
            cleanup()
            error("This core does not expose SNES execute callbacks; use BSNES.")
        end
        callbacks[#callbacks + 1] = id
    end
end
event.onexit(cleanup, "DKC3BananaDamageCleanup")
while not closed do
    local enabled = forms.ischecked(checked) == true
    if enabled and #callbacks == 0 then attach()
    elseif not enabled and #callbacks ~= 0 then detach() end
    emu.frameadvance()
end
cleanup()
