# Third-party notices

No code was transcribed or closely translated from third-party projects. The protocol facts (usage pages, HID++ feature ids, report framing, ACK layout) were re-implemented in C# from this project's own Phase 4 probes. Nothing from `notno/creative-console-daemon` (no licence) was consulted as a code source.

If a routine from an MIT or Apache-2.0 reference (Julusian/node-logitech-mx-creative-console, hcooper-idealbuilders/mx-creative-controller, digitarald/mx-keypad-ahp-bridge, AprilNEA/OpenLogi, qubernetic/keyvo) is ever translated here, add its copyright and licence notice to this file in the same change.

Runtime dependency: System.Drawing.Common (part of the Windows Forms framework reference, MIT, Microsoft) for JPEG encoding.

Input layer (`v3/services/input`): written from the Win32 API documentation (low-level hooks, SendInput, Raw Input). No third-party code. OpenLogi's study (MIT OR Apache-2.0, AprilNEA/OpenLogi 0cae2818) informed only the general approach; nothing was copied or translated.
