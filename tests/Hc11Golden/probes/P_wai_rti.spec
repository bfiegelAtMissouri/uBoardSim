# W17: reset clears RTIF, so no interrupt is taken at CLI and WAI ends at the first RTI period: CNT = 1, where Wookie,
# which starts with RTIF set, counts 2.
# W15: RTIF is set at the end of the period (Wookie: 8 E cycles before) and the routine starts 12 E cycles after it
# (Wookie: 2), so T1 is 18 E cycles later than in Wookie, as in P_lat_wai.
memory 0000
01
memory 0004
2B
register B 2B
