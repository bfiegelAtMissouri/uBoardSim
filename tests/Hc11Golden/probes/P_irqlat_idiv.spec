# P_irqlat_idiv: where the Motorola documents give a different result than Wookie 2.3.6
# (tools/measurements/wookie/WookieQuirks.md). Written by tools/measurements/wookie/goldens/gen_spec.py.
# W15: entering an interrupt routine takes 12 E cycles, an interrupt ending WAI reaches the routine 12 E cycles later, and RTIF is set at the end of each period.
memory 0001
2B
