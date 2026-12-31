# Bundled binary: `dropbearmulti`

`dropbearmulti` is a statically-linked **aarch64** build of **Dropbear SSH**,
taken from the SpeakerLab AS09A toolkit and bundled here so the installer
(`l09g-uart-root.exe --install`) can deploy a **key-only** SSH server onto the
speaker over UART. It is embedded into the `.exe` as a resource and its hash is
re-checked on the device after transfer.

- size: **416624** bytes
- sha256: **15579bf4482e90642a8ec42885c95f718fc1b67657760014f1bd72b101d1d133**

Dropbear is distributed under an MIT-style license, © Matt Johnston and others.
Project: <https://matt.ucc.asn.au/dropbear/dropbear.html>

It ships as `dropbear` (server) and `dropbearkey` via argv0 symlinks created on
the device. No keys are bundled — you supply your own public key with
`--pubkey`.
