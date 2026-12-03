# Windows chart audio check

Run on a Windows machine with its default output connected, unmuted, and free of other audio. The check plays synthetic tones and measures the Windows output through WASAPI loopback.

```powershell
pwsh -File Tools/Diagnostics/MajViewSync/Make-Fixture.ps1 -Ffmpeg ffmpeg
dotnet run --project Tools/Diagnostics/MajViewSync/WindowsAudio -- .work/majview-sync-fixture
```

The check plays the 220 Hz fixture track after seeking and confirms that the PV picture appears without its 1400 Hz soundtrack. It checks mute, track volume, pause, resume, and pitch at 0.1× and 2×. With the song muted, it also measures the onset of four feedback channels and verifies that the touch hold riser stops. This is separate from the default test run.

Append `--hits` to play a three-note Simai chart through the native preview session. The probe measures the soundtrack alone, silence with both levels at zero, and automatically triggered TAP sounds with the soundtrack at zero. Pass a Windows render endpoint ID after `--hits` to check a particular device. Use a quiet output for the loopback comparison.
