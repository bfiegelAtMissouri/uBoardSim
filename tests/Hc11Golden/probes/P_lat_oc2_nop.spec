# P_lat_oc2_nop: where the Motorola documents give a different result than Wookie 2.3.6
# (tools/measurements/wookie/WookieQuirks.md). Written by tools/measurements/wookie/goldens/gen_spec.py.
# W15: entering an interrupt routine takes 12 E cycles, an interrupt ending WAI reaches the routine 12 E cycles later, and RTIF is set at the end of each period.
memory 0100
10 12 C0 14 14 E3 C0 12 19 B5 C0 15 1E 88 C0 14
memory 0110
23 59 C0 12 28 2B C0 15 2C FE C0 14 31 CF C0 12
memory 0120
36 A1 C0 15 3B 74 C0 14 40 45 C0 12 45 17 C0 15
memory 0130
49 EA C0 14 4E BB C0 12 53 8D C0 15 58 60 C0 14
