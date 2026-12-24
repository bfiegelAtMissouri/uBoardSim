# Measured on real boards

Where the datasheet leaves behavior undefined, the sketch `tests/Sketches/HardwareProbe` measured it on one Arduino Uno
and one Arduino Mega 2560 with nothing connected, and the simulator follows the measurement. One chip of each was
measured, so other chips may differ.

| Behavior | Uno (ATmega328P) | Mega (ATmega2560) | The simulator |
|---|---|---|---|
| Changing ACIS1:0 | Sets no ACI | Sets no ACI | Sets no ACI |
| Setting ACD | ACO reads 0; with ACO 1 before, a falling edge (ACI in toggle and falling modes) | The same | The same |
| Clearing ACD | With the inputs giving 1, a rising edge (ACI in toggle and rising modes) | The same | The same |
| LPM from the application section into the locked boot loader section (lock bits 0x0F) | Not measured: this Uno's lock bits were 0xFF | 0x01 for every byte | 0x01, on both chips |
| Lock byte read with BLBSET | 0xFF | 0xCF for lock bits 0x0F: the unused bits 7:6 read 1 | Bits 7:6 read 1 |
| Bandgap conversions after AVCC to 1.1 V | Rise from 210 to 1023 over 5.1 ms | Rise from 208 to 1023 over 4.4 ms | The AREF capacitor discharges toward 0 V with τ = 3.3 ms (Uno) or 2.8 ms (Mega) until it reaches 1.1 V (`ArefCapacitor`), within 25 counts of the boards |
| Bandgap conversions after 1.1 V to AVCC | Settle within 0.7 ms | Settle within 0.6 ms | The capacitor charges toward AVCC with τ = 0.25 ms (Uno) or 0.24 ms (Mega) |
| Differential ADC0 - ADC0 at 10x, from the first conversion after leaving a single-ended input at 1023 | Not on the ATmega328P | -2 to 0 throughout, the same before and after 125 µs | The exact result, 0 |

The Nano and the Fio use an ideal reference: their AREF pins were not measured. The capacitor's charge from below an
internal reference (such as 1.1 V to 2.56 V on the Mega) was not measured; the simulator uses the AVCC time constant.
