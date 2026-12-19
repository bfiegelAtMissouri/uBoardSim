# W16: in the Motorola spec behavior, every instruction that uses the stack stops with "stack undefined" before any
# LDS; Wookie checks only JSR, BSR, RTS, PSHx, PULx, INS, and DES.
stop Error Stack-related instruction fetched at c000, but stack undefined
register SP 0
register PC C000
register CCR 50
