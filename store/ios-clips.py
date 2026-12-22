"""Puts the sample videos and six clips into the app on a simulator, for the store pictures. Close the app first.
Usage: ios-clips.py CONTAINER FOLDER [slow] [crossfade]

CONTAINER is the app's data folder: xcrun simctl get_app_container DEVICE io.github.lowkeyspectator.simplevideoeditor data
FOLDER holds the videos of footage/make.sh. The clips that were there before are kept in highlights-before.json."""
import json, os, shutil, sys, uuid
#         video, its length, where the clip starts, its length
CLIPS = [('Balloon festival', 762, 3.0, 9.5), ('Sunday match', 684, 39.3, 8.0), ('Fireworks over the bay', 524, 30.0, 8.0),
         ('Evening at the lake', 203, 20.0, 6.4), ('Northern lights', 371, 32.0, 8.0), ('First snow', 118, 9.0, 5.4)]
if len(sys.argv) < 3: sys.exit(__doc__)
container, folder, options = sys.argv[1], sys.argv[2], sys.argv[3:]
if '/CoreSimulator/Devices/' not in container: sys.exit("That isn't an app's folder on a simulator, so I leave it alone.")
videos, home = container + '/Documents/Videos', container + '/Library/Application Support/simple_video_editor'
os.makedirs(videos, exist_ok=True); os.makedirs(home, exist_ok=True)
for name in sorted(os.listdir(folder)):
    if name.endswith('.mp4'): shutil.copy2(f'{folder}/{name}', f'{videos}/{name}')    # keeps the date, which the app shows
shots = []
for name, whole, start, length in CLIPS:
    path = f'{videos}/{name}.mp4'
    shot = dict(id=str(uuid.uuid4()).upper(), path=path, title=name, start=start, end=round(start + length, 4), sourceDuration=whole, sourceSize=os.path.getsize(path))
    if 'slow' in options and name == 'Sunday match': shot['speed'] = 0.5
    shots.append(shot)
clips = home + '/highlights.json'
if os.path.exists(clips): shutil.copy2(clips, home + '/highlights-before.json')
with open(clips, 'w') as f: json.dump(dict(shots=shots, **({'fade': 'crossfade'} if 'crossfade' in options else {})), f, indent=2)
print(len(os.listdir(videos)), 'videos,', len(shots), 'clips')
