# P_lat_oc2_wai: where the Motorola documents give a different result than Wookie 2.3.6
# (tools/measurements/wookie/WookieQuirks.md). Written by tools/measurements/wookie/goldens/gen_spec.py.
# W15: entering an interrupt routine takes 12 E cycles, an interrupt ending WAI reaches the routine 12 E cycles later, and RTIF is set at the end of each period.
memory 0100
10 11 C0 13 14 E3 C0 13 19 B5 C0 13 1E 87 C0 13
memory 0110
23 59 C0 13 28 2B C0 13 2C FD C0 13 31 CF C0 13
memory 0120
36 A1 C0 13 3B 73 C0 13 40 45 C0 13 45 17 C0 13
memory 0130
49 E9 C0 13 4E BB C0 13 53 8D C0 13 58 5F C0 13
