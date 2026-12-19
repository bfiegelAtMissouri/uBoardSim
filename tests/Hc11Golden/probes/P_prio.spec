# W15: 12 E cycles to enter each routine (Wookie: 11) and RTIF at the end of each period (Wookie: 8 E cycles before).
# The value is the simulator's: T1, read after the fourth timer overflow, is 8 E cycles later than in Wookie;
# gen_spec.py's timing model does not cover this program.
memory 0004
5E
register B 5E
