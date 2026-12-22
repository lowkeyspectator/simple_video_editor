#!/bin/bash
# Makes the test videos: make.sh <folder>. Every frame carries its own number as 16 black or white cells across the
# top quarter, and there is a beep at every whole second, so a test can tell exactly what it is seeing and hearing.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
mkdir -p "$1"; cd "$1"
cp "$here"/*.mp4 .
from() { ffmpeg -v error -nostdin -y "$@"; }
h264="-c:v libx264 -preset veryfast -crf 26 -g 60 -bf 3"
aac="-c:a aac -b:a 96k"
(
  from -i count30.mp4 $h264 $aac x264.mp4
  from -i x264.mp4 -c copy -movflags frag_keyframe+empty_moov+default_base_moof fragmented.mp4 &
  from -i x264.mp4 -c copy x264.mkv &
  from -i x264.mp4 -c copy x264.mov &
  # Many cameras don't compress the sound.
  from -i x264.mp4 -c:v copy -c:a pcm_s16le camera.mov &
  # Cut without re-encoding, as phones do: the file still holds the pictures before the cut.
  from -ss 3.5 -i x264.mp4 -c copy trimmed.mp4 &
  # The sound begins half a second late.
  from -i x264.mp4 -itsoffset 0.5 -i x264.mp4 -map 0:v -map 1:a -c copy late.mp4 &
  # The sound ends six seconds before the pictures.
  from -i x264.mp4 -t 13.9 -i x264.mp4 -map 0:v -map 1:a -c copy early.mp4 &
  from -i x264.mp4 -c copy -an silent.mp4 &
  # Many hands, close and loud, as Tests/Media/SoundEncoderTests.cs claps: as it is, and as a phone packs it. Without
  # noise that every decoder makes up on its own, never the same twice.
  clap="(random(0)*2-1)*lt(mod(n,280),18)"
  for as in "mov pcm_s16le" "mp4 aac -aac_pns 0"; do
    from -i x264.mp4 -f lavfi -i "aevalsrc='$clap|if(eq(n,0),st(0,7));$clap':s=48000:d=14" -map 0:v -map 1:a -t 14 -c:v copy -c:a ${as#* } -b:a 256k claps.${as%% *} &
  done
  wait
) &
from -i count30.mp4 -c:v libx264 -preset veryfast -crf 26 -g 300 -keyint_min 300 -sc_threshold 0 -bf 3 $aac long.mp4 &
from -i count30.mp4 -c:v libx264 -preset veryfast -crf 26 -x264-params keyint=60:min-keyint=60:open-gop=1:bframes=3 $aac opengop.mp4 &
from -i count30.mp4 -c:v libx265 -preset superfast -x265-params log-level=error:keyint=60:min-keyint=60:open-gop=0 -crf 28 -tag:v hvc1 $aac hevc.mp4 &
from -i count30.mp4 -c:v libx265 -preset superfast -x265-params log-level=error:keyint=60:min-keyint=60:open-gop=1:bframes=4 -crf 28 -tag:v hvc1 $aac hevc-open.mp4 &
from -i count30.mp4 -vf scale=out_color_matrix=bt2020:out_range=tv,format=yuv420p10le -c:v libx265 -preset superfast -crf 28 -tag:v hvc1 \
  -x265-params log-level=error:keyint=60:colorprim=bt2020:transfer=arib-std-b67:colormatrix=bt2020nc \
  -color_primaries bt2020 -color_trc arib-std-b67 -colorspace bt2020nc $aac hdr.mp4 &
# Stored on its side with a note to turn it, like a phone held upright.
( from -i count30.mp4 -vf scale=360:640,setsar=1,transpose=2 $h264 $aac side.mp4; from -display_rotation -90 -i side.mp4 -c copy rotated.mp4; rm side.mp4 ) &
from -i count30.mp4 -vf scale=360:640,setsar=1 $h264 $aac tall.mp4 &
from -i count30.mp4 -vf "select='mod(n,7)-3',setpts=PTS" -fps_mode vfr $h264 $aac uneven.mp4 &
from -i count30.mp4 -vf setpts=PTS/2 -r 60 -af atempo=2 $h264 $aac fast60.mp4 &
# What people really edit: full HD at 60 frames a second with five seconds between key pictures, as online videos have.
from -i count30.mp4 -vf "setpts=PTS/2,scale=1920:1080:flags=neighbor,noise=alls=6:allf=t" -r 60 -af atempo=2 -c:v libx264 -preset veryfast -crf 24 -g 300 -keyint_min 300 -sc_threshold 0 -bf 3 $aac big.mp4 &
from -i count30.mp4 -vf "setpts=PTS*1.001" -r 30000/1001 -an $h264 ntsc.mp4 &
from -i count30.mp4 $h264 -c:a aac -b:a 64k -ar 44100 -ac 1 mono44.mp4 &
from -i count30.mp4 $h264 -c:a ac3 -ac 6 -b:a 256k surround.mp4 &
from -i count30.mp4 -t 6 -c:v libvpx-vp9 -deadline realtime -cpu-used 8 -g 60 -c:a libopus -b:a 64k vp9.webm &
from -i count30.mp4 -t 6 -c:v libsvtav1 -preset 12 -g 60 $aac av1.mp4 &
# Two minutes of quiet noise that gets loud at 0:30 and 1:20.
from -f lavfi -i "testsrc2=size=320x180:rate=10:duration=120" -f lavfi -i "aevalsrc='(0.01+0.5*between(t,30,32)+0.5*between(t,80,82))*(random(0)*2-1)':s=48000:d=120" \
  -c:v libx264 -preset veryfast -g 50 $aac cheers.mp4 &
# Music: five seconds that go on into their own beginning without a seam. Each second begins with a chirp and has a hum of
# its own, and the right side is half as loud. Tests/Media/SongTests.cs knows the same formula. Apple's apps made those
# in songs/, the second one with half of the sound guessed from the other half (HE-AAC).
(
  mkdir -p songs; cd songs; cp "$here"/songs/* .
  from -f lavfi -i "aevalsrc='0.3*sin(2*PI*(440+110*floor(mod(t,5)))*t)+lt(mod(t,1),0.05)*0.4*sin(2*PI*(1000*mod(t,1)+50000*mod(t,1)*mod(t,1)))':s=44100:d=5" \
    -af "pan=stereo|c0=c0|c1=0.5*c0" song.wav
  from -i song.wav -c:a libmp3lame -b:a 128k song.mp3
  from -i song.wav -f lavfi -i testsrc2=size=300x300:rate=1:duration=1 -map 0:a -map 1:v -c:v mjpeg -disposition:v attached_pic -id3v2_version 3 -c:a libmp3lame -q:a 4 cover.mp3
  # Without the note that says how long it is.
  from -i song.wav -c:a libmp3lame -q:a 4 -write_xing 0 bare.mp3
  from -i song.wav -ar 22050 -ac 1 -c:a libmp3lame -b:a 64k half.mp3
  # Without noise that every decoder makes up on its own, never the same twice.
  from -i song.wav -c:a aac -b:a 128k -aac_pns 0 song.m4a
  from -i song.wav -c:a alac lossless.m4a
  from -i song.wav -c:a aac -b:a 128k song.aac
  from -i song.wav -c:a wmav2 -b:a 128k song.wma
  from -i song.wav song.flac
  from -i song.wav -ar 96000 -sample_fmt s32 fine.flac
  from -i song.wav -ar 22050 -ac 1 -c:a pcm_s24le mono.wav
  from -i song.wav -af "pan=5.1|c0=c0|c1=c1|c2=0*c0|c3=0*c0|c4=0*c0|c5=0*c0" -c:a aac -b:a 320k surround.m4a
) &
# Somebody who speaks, with pauses. Not every ffmpeg can.
( mkdir -p voices; from -f lavfi -i "flite=voice=slt:text='What a shot. Look at that, straight over the fence! Six runs, and the crowd goes wild. Now, here he comes again. Short and wide, and that is out. Caught at the back. What a match this is, stay with us.'" -ar 48000 -ac 2 -t 14 voices/speech.wav || rm -f voices/speech.wav ) &
fail=0; for job in $(jobs -p); do wait "$job" || fail=1; done
ls -l . songs; exit $fail
