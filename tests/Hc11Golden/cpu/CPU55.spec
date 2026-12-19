# CPU55: where the Motorola documents give a different result than Wookie 2.3.6
# (tools/measurements/wookie/WookieQuirks.md). Written by tools/measurements/wookie/goldens/gen_spec.py.
# W10: SBC computes A - M - C, with C and V from that subtraction.
# W14: a 16-bit read of TCNT returns both bytes from the same moment.
memory 1180
29 34 F5 08 19 50 7A 0F F0 FF 5C 00 79 00 00 34
memory 1390
2D 3B 57 8C CF 7F FF 0F F0 F0 85 00 77 00 00 3B
