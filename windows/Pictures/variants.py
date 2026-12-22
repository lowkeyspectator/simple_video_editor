"""Only for one test: other ways to lay out the small films. variants.py FILM FOLDER"""
import os, struct, sys
d = bytearray(open(sys.argv[1], 'rb').read()); name = os.path.splitext(os.path.basename(sys.argv[1]))[0]; out = sys.argv[2]; os.makedirs(out, exist_ok=True)
u = lambda at: struct.unpack('>I', d[at:at + 4])[0]
def boxes(a, b):
    while a + 8 <= b:
        n = u(a); yield bytes(d[a + 4:a + 8]).decode('latin1'), a + 8, a + n; a += n
def find(a, b, *path):
    for want in path: a, b = next((x, y) for t, x, y in boxes(a, b) if t == want)
    return a, b
moov = find(0, len(d), 'moov'); mdat = find(0, len(d), 'mdat')
tracks = []
for t, a, b in boxes(*moov):
    if t != 'trak': continue
    st = find(a, b, 'mdia', 'minf', 'stbl'); z = find(*st, 'stsz')[0]; c = find(*st, 'stco')[0]
    sizes = [u(z + 12 + 4 * i) for i in range(u(z + 8))]; each = 30 if bytes(d[find(a, b, 'mdia', 'hdlr')[0] + 8:][:4]) == b'vide' else 45
    chunks = [(u(c + 8 + 4 * i), sum(sizes[i * each:i * each + each])) for i in range(u(c + 4))]
    tracks.append((c, chunks, 1.0 if each == 30 else 0.96))
def save(kind, places, data):
    head = bytearray(d[:mdat[0]]); head[mdat[0] - 8:mdat[0] - 4] = struct.pack('>I', len(data) + 8)
    for (c, _, _), where in zip(tracks, places):
        for i, at in where.items(): head[c + 8 + 4 * i:c + 12 + 4 * i] = struct.pack('>I', at)
    open(f'{out}/{name} {kind}.mp4', 'wb').write(head + data)
# The last piece of each track once more at the end.
data = bytearray(d[mdat[0]:mdat[1]]); places = []
for c, chunks, _ in tracks: places.append({len(chunks) - 1: mdat[0] + len(data)}); data += d[chunks[-1][0]:sum(chunks[-1])]
save('tail', places, data)
# Everything as often as it is played, as in any other film.
data = bytearray(); places = [{}, {}]
for _, k, i in sorted((i * length, k, i) for k, (_, chunks, length) in enumerate(tracks) for i in range(len(chunks))):
    at, size = tracks[k][1][i]; places[k][i] = mdat[0] + len(data); data += d[at:at + size]
save('long', places, data)
