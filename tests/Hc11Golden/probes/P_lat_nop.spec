# P_lat_nop: where the Motorola documents give a different result than Wookie 2.3.6
# (tools/measurements/wookie/WookieQuirks.md). Written by tools/measurements/wookie/goldens/gen_spec.py.
# W15: entering an interrupt routine takes 12 E cycles, an interrupt ending WAI reaches the routine 12 E cycles later, and RTIF is set at the end of each period.
memory 0100
20 14 C0 0F 40 14 C0 0C 60 13 C0 0D 80 14 C0 0F
memory 0110
A0 14 C0 0C C0 13 C0 0D E0 14 C0 0F 00 14 C0 0C
memory 0120
20 13 C0 0D 40 14 C0 0F 60 14 C0 0C 80 13 C0 0D
memory 0130
A0 14 C0 0F C0 14 C0 0C E0 13 C0 0D 00 14 C0 0F
