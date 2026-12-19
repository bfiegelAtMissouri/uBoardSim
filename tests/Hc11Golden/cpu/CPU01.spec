# CPU01: where the Motorola documents give a different result than Wookie 2.3.6
# (tools/measurements/wookie/WookieQuirks.md). Written by tools/measurements/wookie/goldens/gen_spec.py.
# W14: a 16-bit read of TCNT returns both bytes from the same moment.
memory 1250
29 3F FE 23 18 00 00 0F F0 13 0F 00 78 00 00 3F
memory 1340
09 A3 E6 00 FF 2A 4D 0F F0 90 64 00 77 00 00 A3
