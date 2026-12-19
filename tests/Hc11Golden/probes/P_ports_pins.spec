# W22: STAF (PIOC bit 7) is read-only, so writing $FF to PIOC reads back $7F; Wookie reads back what was written.
# PIOC written with $C0 reads $40, and LDAA of it leaves N clear.
memory 0005
40 40
register A 40
register CCR 50
