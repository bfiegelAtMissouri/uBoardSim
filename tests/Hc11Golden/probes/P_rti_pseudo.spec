# W17: reset clears RTIF, so the first interrupt comes at the end of the first RTI period, not at CLI, and the third
# comes one period ($2000 E cycles) later than in Wookie.
# W15: RTIF at the end of the period (Wookie: 8 E cycles before) and 12 E cycles to enter the routine (Wookie: 11).
# The values are the simulator's: T1 is $200B later than in Wookie, one period plus 11 E cycles, which the 9 E cycles
# of W15 and the 8-cycle polling loop account for; gen_spec.py's timing model does not cover this program.
memory 0003
60 3A
register A 60
register B 3A
