# CPU49: where the Motorola documents give a different result than Wookie 2.3.6
# (tools/measurements/wookie/WookieQuirks.md). Written by tools/measurements/wookie/goldens/gen_spec.py.
# W14: a 16-bit read of TCNT returns both bytes from the same moment.
memory 1270
19 A3 DF 8A B1 05 31 0F F0 DF 17 00 7A 00 00 A3
memory 1330
17 29 BE FF FE 00 7C 0F EF 09 80 00 78 00 29 29
