# Wookie probes

Programs run in Wookie 2.3.6 (under Wine) to settle behavior the documentation does not describe. The results are in
docs/reference/ucsim.md ("Checked by running Wookie") and in `tests/UBoardSim.Tests`.

| Program | What it showed |
|:--|:--|
| Q_illegal_vec | Wookie stops on an illegal opcode even when the vector at $FFF8 is set |
| Q_periph | OC2F, TOF, and RTIF set; SCI, SPI, and A/D change nothing; OC2 does not drive PA6 |
| Q_rti | RTI period of 8192 E cycles |
| Q_tint | TOF, OC2, and RTI interrupts |
| Q_ic | input capture 1 on PA2 latches TCNT into TIC1 |
| Q_map, Q_rug, Q_rugb | Rug Warrior memory maps and start addresses; ports B and C are the bus |
| Q_unlabeled, Q_unl2, Q_vw3 | Variable Watch rows |
| Q_page | the PAGE listing header |
| Q_vw4 | Variable Watch rows for RMB with odd counts; used to try Add, Modify, Delete, and Base |
| Q_rti2 | 64 RTI interrupts in 8 timer overflows; TFLG2 right after starting |
| Q_pacnt | the pulse accumulator counts PA7 edges |
| Q_display_0123 | 4-character display (one of 32 programs covering $00-$7F, plus two for $80-$FF) |
