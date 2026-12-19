# CPU54: where the Motorola documents give a different result than Wookie 2.3.6
# (tools/measurements/wookie/WookieQuirks.md). Written by tools/measurements/wookie/goldens/gen_spec.py.
# W10: SBC computes A - M - C, with C and V from that subtraction.
# W13: E-clock cycles from the guide.
# W14: a 16-bit read of TCNT returns both bytes from the same moment.
memory 1210
11 21 3F 31 A2 84 19 0F F0 54 D2 00 77 00 00 21
memory 1240
29 74 D7 0F 0F 32 A9 0F F0 09 90 00 77 00 00 74
memory 1260
19 46 EB BD 78 81 CD 0F F0 AA 42 00 77 00 00 46
memory 1310
09 5F F0 E1 A7 FF FF 0F F0 7F 00 00 76 00 00 5F
memory 1320
39 01 AF 7F FF 03 67 0F F0 D0 01 00 76 00 00 01
memory 1330
02 90 1F 00 00 D3 E6 0F F0 7C E9 00 76 00 00 90
memory 1340
39 63 F7 38 8A E6 7F 0F F0 99 09 00 76 00 00 63
memory 1350
30 55 0D 7F FF 12 34 0F F0 DA 0F 00 76 00 00 55
memory 1360
14 AF 00 0F 0F 00 00 0F F0 AA FE 00 76 00 00 AF
memory 1370
31 AA 7F 00 00 99 53 0F F0 C8 BD 00 76 00 00 AA
memory 1380
2B 39 8F B1 C6 B9 5E 0F F0 80 86 00 76 00 00 39
memory 1390
08 53 AA 00 01 13 0E 0F F0 55 00 00 76 00 00 53
memory 13A0
3B BE 8F 12 34 05 35 0F F0 81 D1 00 76 00 00 BE
memory 13B0
20 60 02 EA 23 55 4A 0F F0 99 E6 00 76 00 00 60
memory 13C0
20 FF 67 41 D1 92 4E 0F F0 05 FD 00 76 00 00 FF
memory 13D0
30 60 48 2B 61 C5 E7 0F F0 12 95 00 76 00 00 60
memory 13E0
22 F6 5B 07 A8 80 00 0F F0 6B FC 00 76 00 00 F6
memory 13F0
39 D5 FF FF FE 3C 1B 0F F0 09 90 00 76 00 00 D5
memory 1400
10 10 6E B8 74 AD 5A 0F F0 90 02 00 76 00 00 10
