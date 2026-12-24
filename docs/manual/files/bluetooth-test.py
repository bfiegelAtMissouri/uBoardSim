# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.

# A Feather that a phone reads and writes over Bluetooth LE.
# "Counter" counts seconds; "Message" shows what the phone writes to it.
import time
import _bleio

SERVICE = _bleio.UUID("5b1d0101-7a3e-4c55-9e0b-1f2a3b4c5d6e")
COUNTER = _bleio.UUID("5b1d0102-7a3e-4c55-9e0b-1f2a3b4c5d6e")
MESSAGE = _bleio.UUID("5b1d0103-7a3e-4c55-9e0b-1f2a3b4c5d6e")
NAME = b"Feather"

adapter = _bleio.adapter
adapter.enabled = True
service = _bleio.Service(SERVICE)
counter = _bleio.Characteristic.add_to_service(
    service, COUNTER,
    properties=_bleio.Characteristic.READ | _bleio.Characteristic.NOTIFY,
    write_perm=_bleio.Attribute.NO_ACCESS,
    max_length=20, initial_value=b"0")
message = _bleio.Characteristic.add_to_service(
    service, MESSAGE,
    properties=_bleio.Characteristic.READ | _bleio.Characteristic.WRITE,
    max_length=20, initial_value=b"hello")

advertisement = b"\x02\x01\x06" + b"\x11\x07" + bytes(SERVICE.uuid128)
scan_response = bytes([len(NAME) + 1, 0x09]) + NAME

print("Bluetooth test")
connected = False
last = b"hello"
seconds = 0
while True:
    if adapter.connected != connected:
        connected = adapter.connected
        print("connected" if connected else "disconnected")
    if not adapter.connected and not adapter.advertising:
        adapter.start_advertising(advertisement, scan_response=scan_response, connectable=True)
        print("advertising")
    seconds += 1
    counter.value = str(seconds).encode()
    if message.value != last:
        last = message.value
        print("the phone wrote:", str(last, "utf-8"))
    time.sleep(1)
