"""Exercise BizHawk Lua pickup logic using real SNES frames, with no screenshots."""
import ctypes as C, sys, tempfile, hashlib
from pathlib import Path
from lupa import LuaRuntime
from snes_cli import Core, core_diagnostics

core_path, rom_path, script = map(Path,sys.argv[1:4])
rom = rom_path.read_bytes()
assert hashlib.sha256(rom).hexdigest() == '2277a2d8dddb01fe5cb0ae9a0fa225d42b3a11adccaeafa18e3c339b3794a32b'
lua = LuaRuntime()
effect = lua.execute(script.read_text())
assert list(effect.pickups.values()) == [0xb7ec9b,0xbbcfff,0xbbd03f]

def run(path, mode, stage):
    seen=[]; first=None; snapshot=None; out={}
    with core_diagnostics(), Core(core_path,path) as c:
        base = c._fn("retro_get_memory_data", C.c_void_p, C.c_uint)(2)
        ram = (C.c_uint8 * 0x20000).from_address(base)
        def rd(a): return ram[a]+256*ram[a+1]
        def wr(a,v): ram[a],ram[a+1]=v&255,v>>8
        def snap():
            active=rd(0x4f9)
            return dict(level=rd(0xc0), flags=rd(0x5af), lives=rd(0x5d5), leader=active,
                        flags_a=rd(active+0x3a), state=rd(active+0x38),
                        banana=rd(0x5d3), pending=rd(0x17c6))
        @C.CFUNCTYPE(None, C.c_uint)
        def hook(pc):
            nonlocal first, snapshot
            if pc == 0xB89302:
                seen.append((n, 'native23'))
                return
            if stage is not None and rd(0xc0)!=stage: return
            if first is None:
                first=n; snapshot=snap()
                assert snapshot['flags'] & 0x4000, snapshot
                if mode=='single':
                    wr(0x5af, rd(0x5af)&~0x4000) # fixture: enter pickup with one Kong
                if mode=='invulnerable':
                    addr=rd(0x4f9)+0x3a
                    wr(addr,rd(addr)|0x0100)  # fixture: protected from enemy collision
            if mode!='disabled' and n==first:
                seen.append((n,hex(pc),effect.on_pickup(rd,wr,lambda addr:rom[addr])))
        c._fn("retro_dkc3_set_exec_probe",None,type(hook))(hook)
        for n in range(1,5001):
            c.step(0)
            if first is not None and n in (first,first+4,first+30,first+65,first+120):
                out[n-first]=snap()
            if first is not None and n==first+120: break
    return first,snapshot,out,seen[:35]

with tempfile.TemporaryDirectory() as d:
    for stage in (None,0x25):
        p=Path(d)/'dkc3.sfc'
        image=bytearray(rom)
        if stage:
            image[0x3e8406:0x3e8426]=bytes.fromhex('be88')*16
        p.write_bytes(image)
        results={mode:run(p,mode,stage) for mode in ('disabled','enabled','single','invulnerable')}
        off, on, single, protected = (results[k] for k in ('disabled','enabled','single','invulnerable'))
        assert all(x[0] == off[0] and x[1] == off[1] and x[2][0]['banana'] == off[2][0]['banana'] for x in results.values())
        assert off[2][120]['flags'] & 0x4000 and not off[3], off
        assert not (on[2][120]['flags'] & 0x4000) and on[2][120]['lives'] == 5 and on[2][120]['leader'] != on[1]['leader'], on
        assert any(ev[1] == 'native23' for ev in on[3]), on
        assert single[2][4]['flags'] & 0x2000 and single[2][120]['lives'] == 4, single
        assert protected[2][120]['flags'] & 0x4000 and protected[2][120]['lives'] == 5 and protected[3][0][2] is False, protected
        print(f"PASS: level ${off[1]['level']:02X}, frame {off[0]}, trigger {on[3][0][1]}; two Kongs/off/invulnerable: 5 lives; one Kong: 4 lives", flush=True)
