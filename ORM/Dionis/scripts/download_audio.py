"""
Dionis — Generate Test Audio Samples
=====================================
Creates short synthetic .wav files for pipeline testing.
Each file simulates a bird call recording at a different frequency.
"""

import struct
import wave
from pathlib import Path
import math

AUDIO_DIR = Path(__file__).resolve().parent.parent / "data" / "audio"

# ── Test birds with distinct frequencies ────────────────────────────────
TEST_BIRDS = [
    ("Guttera_pucherani", 440, 3),    # Eastern Crested Guineafowl — A4 tone
    ("Numida_meleagris", 587, 2),      # Helmeted Guineafowl — D5 tone
    ("Acryllium_vulturinum", 349, 4),  # Vulturine Guineafowl — F4 tone
    ("Agelastes_niger", 698, 2),       # Black Guineafowl — F5 tone
    ("Perdicula_asiatica", 523, 3),    # Jungle Bush Quail — C5 tone
]

SAMPLE_RATE = 44100
AMPLITUDE = 16000


def generate_tone_wav(filename: str, frequency: float, duration_sec: float) -> Path:
    """Generate a .wav file with a sine wave at the given frequency."""
    filepath = AUDIO_DIR / f"{filename}.wav"
    num_samples = int(SAMPLE_RATE * duration_sec)

    with wave.open(str(filepath), "w") as wf:
        wf.setnchannels(1)  # mono
        wf.setsampwidth(2)  # 16-bit
        wf.setframerate(SAMPLE_RATE)

        for i in range(num_samples):
            t = i / SAMPLE_RATE
            value = int(AMPLITUDE * math.sin(2 * math.pi * frequency * t))
            # Add a simple amplitude envelope (fade in/out)
            if i < num_samples * 0.1:
                value = int(value * (i / (num_samples * 0.1)))
            elif i > num_samples * 0.9:
                value = int(value * ((num_samples - i) / (num_samples * 0.1)))
            wf.writeframes(struct.pack("<h", value))

    size_kb = filepath.stat().st_size / 1024
    print(f"  ✓ {filepath.name}  ({frequency} Hz, {duration_sec}s, {size_kb:.1f} KB)")
    return filepath


def main() -> None:
    AUDIO_DIR.mkdir(parents=True, exist_ok=True)

    # Clean previous test files
    for old in AUDIO_DIR.glob("*.wav"):
        old.unlink()
        print(f"  ✗ removed old: {old.name}")

    print(f"\nGenerating test audio files in {AUDIO_DIR}:\n")
    for name, freq, dur in TEST_BIRDS:
        generate_tone_wav(name, freq, dur)

    print(f"\nDone. {len(TEST_BIRDS)} test .wav files created.")
    print("Tip: Set default coordinates in config.yaml or use --lat/--lng flags.")
    print("     These files have distinct frequencies so classification results")
    print("     will be deterministic for testing.\n")


if __name__ == "__main__":
    main()
