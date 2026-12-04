"""Add a test-only CPU probe to the Snes9x commit pinned in the CLI README."""
import sys
from pathlib import Path

path = Path(sys.argv[1]) / "cpuexec.cpp"
source = path.read_text()
marker = "retro_dkc3_set_exec_probe"
if marker not in source:
    declaration = "void S9xMainLoop"
    dispatch = "\t\tRegisters.PCw++;\n\t\t(*Opcodes[Op].S9xOpcode)();"
    if source.count(dispatch) != 1 or source.count(declaration) != 1:
        raise SystemExit("Unsupported Snes9x checkout")
    source = source.replace(declaration, """using DkcExecProbe = void (*)(uint32_t);
static DkcExecProbe dkc_exec_probe;
extern "C" void retro_dkc3_set_exec_probe(DkcExecProbe cb) { dkc_exec_probe = cb; }

""" + declaration)
    source = source.replace(dispatch, """\t\tuint32_t pc = ICPU.ShiftedPB | Registers.PCw;
\t\tif (dkc_exec_probe && (pc == 0xB7EC9B || pc == 0xBBCFFF || pc == 0xBBD03F || pc == 0xB89302))
\t\t\tdkc_exec_probe(pc);
""" + dispatch)
    path.write_text(source)
