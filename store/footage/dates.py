"""Prints where an MP4 file keeps its recording date, and the bytes for another date: offset hex. Usage: dates.py FILE YYYYMMDDhhmm"""
import calendar, struct, sys, time
path, when = sys.argv[1:]
t = int(time.mktime(time.strptime(when, '%Y%m%d%H%M'))) + 2082844800    # MP4 counts from 1904.
f = open(path, 'rb')
def boxes(start, end):
    while start + 8 <= end:
        f.seek(start); size, kind = struct.unpack('>I4s', f.read(8)); head = 8
        if size == 1: size, = struct.unpack('>Q', f.read(8)); head = 16
        if size == 0: size = end - start
        yield kind, start + head, start + size
        start += size
def walk(start, end):
    for kind, a, b in boxes(start, end):
        if kind in (b'moov', b'trak', b'mdia'): yield from walk(a, b)
        elif kind in (b'mvhd', b'tkhd', b'mdhd'): yield kind, a
f.seek(0, 2)
for kind, at in walk(0, f.tell()):
    f.seek(at); version = f.read(1)[0]
    stamp = struct.pack('>QQ', t, t) if version else struct.pack('>II', t, t)
    print(at + 4, stamp.hex(), kind.decode())
