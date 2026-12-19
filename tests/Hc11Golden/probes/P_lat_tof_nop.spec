# P_lat_tof_nop: where the Motorola documents give a different result than Wookie 2.3.6
# (tools/measurements/wookie/WookieQuirks.md). Written by tools/measurements/wookie/goldens/gen_spec.py.
# W15: entering an interrupt routine takes 12 E cycles, an interrupt ending WAI reaches the routine 12 E cycles later, and RTIF is set at the end of each period.
memory 0100
00 12 C0 0C 00 13 C0 0C 00 11 C0 0F 00 12 C0 0F
memory 0110
00 11 C0 0E 00 12 C0 0E 00 11 C0 0D 00 12 C0 0D
memory 0120
00 11 C0 0C 00 12 C0 0C 00 13 C0 0C 00 11 C0 0F
memory 0130
00 12 C0 0F 00 11 C0 0E 00 12 C0 0E 00 11 C0 0D
