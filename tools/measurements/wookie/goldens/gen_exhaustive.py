"""Exhaustive probes: for VAL = 0..255 and 8 condition-code patterns, run one instruction and store (result, CCR)."""
import sys
PATS = [0x00, 0x01, 0x20, 0x21, 0x0E, 0x0F, 0x2E, 0x2F]
# name: (setup lines using VAL (A=VAL loaded before), instruction lines, result-producing lines (value to store in A))
PROBES = {
 "X_TAB":  (["LDAA\tVAL", "LDAB\t#$5A"], ["TAB"], "TBA"),
 "X_TBA":  (["LDAB\tVAL", "LDAA\t#$5A"], ["TBA"], None),
 "X_ASRA": (["LDAA\tVAL"], ["ASRA"], None),
 "X_LSRA": (["LDAA\tVAL"], ["LSRA"], None),
 "X_RORA": (["LDAA\tVAL"], ["RORA"], None),
 "X_ROLA": (["LDAA\tVAL"], ["ROLA"], None),
 "X_ASLA": (["LDAA\tVAL"], ["ASLA"], None),
 "X_DAA":  (["LDAA\tVAL"], ["DAA"], None),
 "X_EOR0": (["LDAA\tVAL"], ["EORA\t#$00"], None),
 "X_EOR8": (["LDAA\tVAL"], ["EORA\t#$80"], None),
 "X_ORA0": (["LDAA\tVAL"], ["ORAA\t#$00"], None),
 "X_AND":  (["LDAA\tVAL"], ["ANDA\t#$FF"], None),
 "X_SBCF": (["LDAA\tVAL"], ["SBCA\t#$FF"], None),
 "X_SBC7": (["LDAA\tVAL"], ["SBCA\t#$7F"], None),
 "X_ADCF": (["LDAA\tVAL"], ["ADCA\t#$FF"], None),
 "X_ADC7": (["LDAA\tVAL"], ["ADCA\t#$7F"], None),
 "X_LSRD": (["LDAA\tVAL", "LDAB\tVAL", "EORB\t#$A5"], ["LSRD"], None),
 "X_ASRM": (["LDAA\tVAL", "STAA\t$0200"], ["ASR\t$0200"], "LDAA $0200"),
 "X_LSRM": (["LDAA\tVAL", "STAA\t$0200"], ["LSR\t$0200"], "LDAA $0200"),
 "X_RORM": (["LDAA\tVAL", "STAA\t$0200"], ["ROR\t$0200"], "LDAA $0200"),
 "X_BCLR": (["LDAA\tVAL", "STAA\t$80"], ["BCLR\t$80 $0F"], "LDAA $80"),
 "X_BSET": (["LDAA\tVAL", "STAA\t$80"], ["BSET\t$80 $0F"], "LDAA $80"),
}
for name, (setup, instr, fetch) in PROBES.items():
    L = [f"* {name}: {' '.join(instr)} for VAL = 0-255 and 8 CCR patterns; (result, CCR) pairs at $4000",
         "\tORG\t$3000", "\tLDS\t#$0FF0", "\tLDY\t#$4000", "\tLDX\t#PATS", "PLOOP\tCLR\tVAL", "ALOOP\tNOP"]
    L += ["\t" + s for s in setup]
    L += ["\tPSHA", "\tLDAA\t0,X", "\tTAP", "\tPULA"]
    L += ["\t" + s for s in instr]
    L += ["\tPSHA", "\tTPA", "\tSTAA\t1,Y", "\tPULA"]
    if fetch: L += ["\t" + fetch.replace(" ", "\t")]
    L += ["\tSTAA\t0,Y", "\tINY", "\tINY", "\tINC\tVAL", "\tBNE\tALOOP", "\tINX", "\tCPX\t#PATEND", "\tBNE\tPLOOP",
          "\tLDAA\t#$A5", "\tSTAA\t0,Y", "\tSTOP",
          "PATS\tFCB\t" + ",".join(f"${p:02X}" for p in PATS), "PATEND\tRMB\t1", "VAL\tRMB\t1"]
    open(name + ".asm", "w").write("\r\n".join(L) + "\r\n")
print(len(PROBES))
