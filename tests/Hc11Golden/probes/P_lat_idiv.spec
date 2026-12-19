# P_lat_idiv: where the Motorola documents give a different result than Wookie 2.3.6
# (tools/measurements/wookie/WookieQuirks.md). Written by tools/measurements/wookie/goldens/gen_spec.py.
# W15: entering an interrupt routine takes 12 E cycles, an interrupt ending WAI reaches the routine 12 E cycles later, and RTIF is set at the end of each period.
memory 0100
20 19 C0 0D 40 14 C0 0E 60 39 C0 0D 80 32 C0 0D
memory 0110
A0 2B C0 0D C0 24 C0 0D E0 1D C0 0D 00 16 C0 0D
memory 0120
20 14 C0 0C 40 36 C0 0D 60 2F C0 0D 80 28 C0 0D
memory 0130
A0 21 C0 0D C0 1A C0 0D E0 13 C0 0D 00 3A C0 0D
