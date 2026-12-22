"""A short tune of our own for the pictures with music: 12 bars at 96 beats a minute, about 30 seconds.
Usage: tune.py tune.wav, then: afconvert -f m4af -d aac -b 96000 tune.wav "Summer evening.m4a" """
import math, struct, sys, wave
RATE, BEAT = 44100, 60 / 96
NOTE = {n: i for i, n in enumerate(["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"])}
def hz(name): return 440 * 2 ** ((NOTE[name[:-1]] + 12 * (int(name[-1]) + 1) - 69) / 12)
tune = """E4 1 G4 1 A4 1.5 G4 .5 | D5 1 B4 1 G4 2 | C5 1 E5 .5 D5 .5 C5 1 A4 1 | A4 1.5 F4 .5 G4 2
E4 1 G4 1 C5 1.5 B4 .5 | D5 1 E5 .5 D5 .5 B4 2 | A4 1 C5 1 F5 1 E5 1 | D5 1.5 C5 .5 A4 2
E5 1 C5 1 A4 1 C5 1 | F5 1 E5 .5 C5 .5 A4 2 | G4 1 B4 1 D5 1 F5 1 | E5 1 C5 3""".replace("|", " ").split()
chords = ["C3 E3 G3", "B2 D3 G3", "A2 C3 E3", "F2 A2 C3", "C3 E3 G3", "B2 D3 G3", "F2 A2 C3", "F2 A2 C3",
          "A2 C3 E3", "F2 A2 C3", "G2 B2 D3", "C3 E3 G3"]
length = int(RATE * (len(chords) * 4 * BEAT + 1.5))
mix = [0.0] * length
def play(freq, start, beats, level, fall, parts):
    first, count = int(start * RATE), int((beats * BEAT + 1.2) * RATE)
    for k in range(min(count, length - first)):
        t = k / RATE
        shape = min(1, t / 0.008) * math.exp(-t * fall) * min(1, (count - k) / (0.2 * RATE))
        mix[first + k] += level * shape * sum(a * math.sin(2 * math.pi * freq * m * t) for m, a in parts)
at = 0.0
for name, beats in zip(tune[::2], map(float, tune[1::2])):
    play(hz(name), at * BEAT, beats, 0.30, 2.2, [(1, 1), (2, 0.35), (3, 0.12)]); at += beats
for bar, names in enumerate(chords):
    for i, name in enumerate(names.split()):
        for beat in ([0, 2] if i == 0 else [i * 0.5, 2 + i * 0.5]):
            play(hz(name), (bar * 4 + beat) * BEAT, 2, 0.16 if i == 0 else 0.10, 1.6, [(1, 1), (2, 0.2)])
top = max(abs(x) for x in mix)
with wave.open(sys.argv[1], "wb") as w:
    w.setnchannels(1); w.setsampwidth(2); w.setframerate(RATE)
    w.writeframes(b"".join(struct.pack("<h", int(x / top * 0.8 * 32767)) for x in mix))
print(f"beats {at:.0f}, seconds {length / RATE:.1f}")
