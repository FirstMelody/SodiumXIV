"""Decode /sodium traceframes from a native-size recording (PyAV + NumPy).

Each marker uses a tag nibble and a wrapping 12-bit counter. A/B identify
the final-color and UI input texture, not the SDK's internal frame type.
"""
import argparse
import csv
import sys

import numpy as np


def read_band(luma, x, y, tags):
    band = luma[y:y+12, x:x+128]
    if band.shape != (12, 128):
        return None
    centers = band.reshape(2, 6, 16, 8)[:, 1:5, :, 2:6].mean(axis=(1, 3))
    contrast = centers[0] - centers[1]
    if np.min(np.abs(contrast)) < 130:
        return None
    code = int.from_bytes(np.packbits(contrast > 0).tobytes(), "big")
    tag = code >> 12
    return (tag, code & 4095) if tag in tags else None


def change(prev, cur):
    if prev is None or cur is None:
        return ""
    return ((cur[1] - prev[1] + 2048) % 4096) - 2048


def decode(frames, center, top, writer):
    writer.writerow(["time_s", "ui", "ui_delta", "texture", "submit", "submit_delta"])
    last = (None, None)
    for t, image in frames:
        mid = image.shape[1]//2 if center is None else center
        ui = read_band(image, mid-132, top+8, (13,))
        slot = read_band(image, mid+4, top+8, (10, 11))
        if (ui, slot) != last:
            writer.writerow([round(t, 6), ui[1] if ui else "", change(last[0], ui),
                             {10:"color", 11:"overlay"}[slot[0]] if slot else "",
                             slot[1] if slot else "", change(last[1], slot)])
        last = ui, slot


def frames(path):
    import av
    with av.open(path) as video:
        for frame in video.decode(video=0):
            yield frame.time, frame.to_ndarray(format="gray")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("video")
    parser.add_argument("--center", type=int, help="game client horizontal center in recording")
    parser.add_argument("--top", type=int, default=0, help="game client top in recording")
    args = parser.parse_args()
    decode(frames(args.video), args.center, args.top, csv.writer(sys.stdout, lineterminator="\n"))
