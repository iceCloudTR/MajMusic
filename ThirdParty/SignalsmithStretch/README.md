# Signalsmith Stretch for Web Audio

MajMusic embeds `SignalsmithStretch.js` from the npm package `signalsmith-stretch` version 1.3.2. The file includes the Web Audio worklet and the compiled WASM. Both run locally. The MIT license ships in `ThirdPartyNotices/SignalsmithStretch.LICENSE`.

The two local changes are marked `MajMusic` in the JavaScript. Buffered playback limits the stretcher's phase-prediction hop at very low tempos to keep sustained notes in tune. The PCM read position still follows the requested rate down to 0.1×. Processor errors during initialization also reject the factory promise. The upstream WASM is unchanged.

The regression in `Tools/Diagnostics/MajViewSync` measures pitch and tempo on the mixed audio output.
