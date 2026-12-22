"""Puts the nine balloons where the iPad's library picture has room for them, so that none touches the title.
Reads scenes.metal and writes it with the new places: place.py < scenes.metal > ipad/scenes.metal

The large picture there is 1376 x 607 points. It shows the video 1376 wide, with 83.5 points cut off above and below."""
import re, sys
ASPECT, HEIGHT, CUT = 16 / 9, 774.0, 83.5
#         x    y    r   colours (0 red, 1 blue, 2 orange, 3 purple, 4 green), in points of that picture
PLACES = [( 560,  300, 21, 1),   # small blue, between green and red
          (1262,  300, 27, 2),   # orange, right
          ( 868,  118, 22, 2),   # small orange, high
          ( 372,  262, 19, 3),   # small purple
          ( 470,  140, 35, 1),   # blue
          (1168,  205, 46, 1),   # blue, right (behind the clip list in picture 4)
          ( 706,  212, 92, 0),   # the big red one
          ( 938,  262, 56, 3),   # purple
          ( 214,  186, 64, 4)]   # green, above the title
rows = ','.join('float4(%.4f,%.4f,%.4f,%d)' % (x / HEIGHT / ASPECT, 1 - (y + CUT) / HEIGHT, r / HEIGHT, c) for x, y, r, c in PLACES)
text, n = re.subn(r'const float4 L\[9\]=\{.*?\};', 'const float4 L[9]={' + rows + '};', sys.stdin.read(), count=1, flags=re.S)
if n != 1: sys.exit('scenes.metal has no list of nine balloons any more.')
sys.stdout.write(text)
