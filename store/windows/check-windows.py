#!/usr/bin/env python3
"""Checks the Windows downloads before people get them: the installer, and a zip for each kind of processor.

    python3 -I check-windows.py FOLDER [COMMIT]

It only reads the files, so it works on any computer. Ends with 0 if every check passed, and with 1 if any failed.
"""
import pathlib, re, struct, sys, zipfile

APP = 'simple_video_editor'
PUBLISHER = 'lowkeyspectator'
MACHINES = {'x64': 0x8664, 'arm64': 0xAA64}
NETWORK = ('winhttp', 'wininet', 'ws2_32', 'mswsock', 'websocket.dll', 'system.net.http', 'windows.web.http')
failed = 0


def say(name, wrong, good=''):
    global failed
    failed += bool(wrong)
    print(f"{'FAIL' if wrong else 'PASS'}  {name:22} {wrong or good}")


def read(data):
    """The kind of processor a Windows program is for, and how many bytes of signature it has."""
    if data[:2] != b'MZ': return None
    head, = struct.unpack_from('<I', data, 60)
    machine, = struct.unpack_from('<H', data, head + 4)
    wide = struct.unpack_from('<H', data, head + 24)[0] == 0x20B
    return machine, struct.unpack_from('<I', data, head + 24 + (112 if wide else 96) + 4 * 8 + 4)[0]


def about(data, key):
    """One of the texts that Windows shows under Properties > Details."""
    key = (key + '\0').encode('utf-16le')
    at = data.rfind(key)
    if at < 0: return ''
    at += len(key)
    at += next(i for i in range(0, 8, 2) if data[at + i:at + i + 2] != b'\0\0')
    end = at
    while data[end:end + 2] not in (b'\0\0', b''): end += 2
    return data[at:end].decode('utf-16le', 'replace').strip()


folder = pathlib.Path(sys.argv[1])
commit = sys.argv[2] if len(sys.argv) > 2 else ''
files = {f.name: f for f in folder.iterdir() if f.suffix in ('.zip', '.exe')}
versions = {m[1] for n in files if (m := re.fullmatch(APP + r'-(\d+(?:\.\d+)+)-windows-(?:setup\.exe|x64\.zip|arm64\.zip)', n))}
if len(versions) != 1 or len(files) != 3:
    sys.exit(f"{folder} should hold one installer and two zips of the same version, but it has: {', '.join(sorted(files)) or 'nothing'}")
version = versions.pop()
print(f'{APP} {version} for Windows\n')

for kind, machine in MACHINES.items():
    path = files[f'{APP}-{version}-windows-{kind}.zip']
    with zipfile.ZipFile(path) as z:
        damaged = z.testzip()
        say(f'{kind} zip', damaged and f'{damaged} is damaged', f'whole, {path.stat().st_size / 1e6:.1f} MB')
        if damaged: continue
        inside = {i.filename.replace('\\', '/'): z.read(i) for i in z.infolist() if not i.is_dir()}
    outside = [n for n in inside if not n.startswith(APP + '/') or '..' in n.split('/')]
    say('  one folder', outside and f'these are outside of it: {outside[:3]}', f'{APP}, with {len(inside)} files')
    exe = inside.get(f'{APP}/{APP}.exe')
    if not exe:
        say('  the app', 'missing')
        continue
    say('  terms of its parts', b'MICROSOFT WINDOWS APP SDK' not in inside.get(f'{APP}/Licenses.txt', b'') and 'Licenses.txt is missing or not complete', 'come with it')
    say('  test material', [n for n in inside if n.endswith('.pdb')][:3], 'none')
    programs = {n: read(d) for n, d in inside.items() if d[:2] == b'MZ' and n.endswith(('.dll', '.exe'))}
    say('  processor', [n for n, (m, _) in programs.items() if m != machine][:3], f'{kind}, all {len(programs)} programs')
    say('  parts by Microsoft', [n for n, (_, signed) in programs.items() if not signed and n != f'{APP}/{APP}.exe'][:3], 'all signed')
    made = about(exe, 'ProductVersion')
    number, _, source = made.partition('+')
    say('  version', number not in (version, version + '.0') and f'the app says {made}', number)
    if commit: say('  made from', source != commit and f'{source or "unknown"}, not {commit}', source)
    else: print(f'      {"  made from":22} {source}')
    text = exe.lower()
    found = [w for w in NETWORK if w.encode() in text or w.encode('utf-16le') in text]
    say('  stays offline', found and f'the app contains {found}, but the privacy policy says that it never connects', 'no network code in the app')

data = files[f'{APP}-{version}-windows-setup.exe'].read_bytes()
is_program = read(data)
say('installer', not is_program and 'not a Windows program', f'{len(data) / 1e6:.1f} MB')
if is_program:
    says = {k: about(data, k) for k in ('ProductName', 'ProductVersion', 'CompanyName')}
    say('  name and publisher', (says['ProductName'], says['CompanyName']) != (APP, PUBLISHER) and str(says), f'{APP}, {PUBLISHER}')
    say('  version', says['ProductVersion'] not in (version, version + '.0') and says['ProductVersion'] or '', version)
    # The notes tell people that Windows will warn them. Change them once this says that it's signed.
    print(f"      {'  signature':22} {'signed' if is_program[1] else 'none, so Windows warns about it'}")

print('\nEvery check passed.' if not failed else f'\nFailed: {failed}')
sys.exit(bool(failed))
