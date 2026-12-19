# CPU15: where the Motorola documents give a different result than Wookie 2.3.6
# (tools/measurements/wookie/WookieQuirks.md). Written by tools/measurements/wookie/goldens/gen_spec.py.
# W14: a 16-bit read of TCNT returns both bytes from the same moment.
memory 11F0
01 EC 66 81 80 80 01 0F F0 09 FE 00 76 00 00 EC
