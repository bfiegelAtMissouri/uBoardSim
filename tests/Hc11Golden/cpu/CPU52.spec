# CPU52: where the Motorola documents give a different result than Wookie 2.3.6
# (tools/measurements/wookie/WookieQuirks.md). Written by tools/measurements/wookie/goldens/gen_spec.py.
# W08: ROR sets V = N xor C.
# W10: SBC computes A - M - C, with C and V from that subtraction.
# W14: a 16-bit read of TCNT returns both bytes from the same moment.
memory 1100
13 42 09 80 01 01 83 0F F0 7F 09 00 7C 00 00 42
memory 1130
23 3A 90 6E 11 0A 9B 0F F0 01 FF 00 7C 00 00 3A
memory 1140
03 32 EA 00 01 07 F3 0F F0 4C AA 00 7C 00 00 32
memory 1150
00 B1 90 6B FA 06 98 0F F0 4B BE 00 7C 00 00 B1
memory 1160
23 DB 81 7F FF 0A 0E 0F F0 70 4D 00 7C 00 00 DB
memory 1180
0A EF FF 12 34 FF FE 0F F0 00 18 00 77 00 00 EF
memory 11A0
10 43 80 EC 00 DB D9 0F F0 AA 10 00 77 00 00 43
memory 11B0
29 82 C4 47 2D 80 E6 0F F0 C2 D1 00 77 00 00 82
memory 11C0
1A D1 1C 19 6F CB 9F 0F F0 80 1F 00 77 00 00 D1
memory 11D0
17 00 F8 EB 5E C8 25 0F F0 F0 AE 00 77 00 00 00
memory 11E0
10 40 87 A2 81 0F C7 0F F0 FF A1 00 77 00 00 40
memory 11F0
29 B4 FE E9 C2 8A 97 0F F0 7F 99 00 77 00 00 B4
memory 1200
2A E1 90 DB 57 7F FF 0F F0 10 D3 00 77 00 00 E1
memory 1210
09 88 F0 FF DF FF FF 0F F0 9B 99 00 77 00 00 88
memory 1220
1A 01 C5 98 F0 00 00 0F F0 FF CE 00 77 00 00 01
memory 1240
1A 5E FF EE 6E FD 10 0F F0 91 FF 00 77 00 00 5E
memory 1270
00 CF 4B 22 16 7F FF 0F F0 55 01 00 77 00 00 CF
memory 12A0
19 B9 AA A5 BC 00 01 0F F0 B4 D9 00 77 00 00 B9
memory 12B0
3A FF D5 08 98 CC AB 0F F0 81 76 00 77 00 00 FF
memory 1490
19 F0 41 2D EB 7F FF 0F F0 85 55 00 77 4C 3B F0
