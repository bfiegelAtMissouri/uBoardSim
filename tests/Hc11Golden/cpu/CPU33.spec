# CPU33: where the Motorola documents give a different result than Wookie 2.3.6
# (tools/measurements/wookie/WookieQuirks.md). Written by tools/measurements/wookie/goldens/gen_spec.py.
# W05: EORA and EORB clear N when the result is positive.
# W14: a 16-bit read of TCNT returns both bytes from the same moment.
memory 1210
21 45 1C F4 A3 80 01 0F F0 AA 09 00 77 00 00 45
memory 1220
11 15 C6 10 05 12 34 0F F0 09 AA 00 77 00 00 15
memory 1280
30 3E 99 7F FF 02 1D 0F F0 30 10 00 77 00 00 3E
memory 1290
01 50 5D 01 00 00 01 0F F0 AA 43 00 77 00 00 50
memory 12B0
00 54 00 00 FF FD 96 0F F0 AA EE 00 77 00 00 54
memory 12D0
11 2A 22 2F CB 49 1D 0F F0 D3 52 00 77 00 00 2A
memory 12F0
30 4F A7 AF D0 E5 BE 0F F0 95 12 00 76 00 00 4F
memory 1310
30 71 FF DC BD F3 77 0F F0 81 81 00 76 00 00 71
memory 1320
31 73 82 80 01 81 0F 0F F0 40 B0 00 76 00 00 73
memory 13B0
11 08 B2 45 CA B9 A0 0F F0 01 09 00 76 00 00 08
memory 13C0
11 1A 09 01 00 80 01 0F F0 91 01 00 76 00 00 1A
memory 1410
21 52 6B 00 01 00 01 0F F0 5A A9 00 79 00 00 52
memory 1470
24 00 81 07 B7 0D FF 0F F0 09 01 00 79 00 00 00
memory 1490
31 7F AA DA 05 7F FF 0F F0 DB FE 00 79 00 00 7F
memory 14A0
21 0A 80 90 30 FF FF 0F F0 0B 00 00 79 00 00 0A
