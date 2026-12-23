"""Generates Data/indicator.gif: a small Catppuccin Mocha pixel-art cat that blinks and bobs.

The release window shows this GIF in a click-through overlay that bounces around the screen
while a job runs. Replace Data/indicator.gif with any transparent-background GIF to customize it.
"""

from PIL import Image, ImageDraw

SCALE = 2
WIDTH, HEIGHT = 32, 32
FRAMES = 12

# Palette indices: 0 is the transparent background index.
TRANSPARENT = (0, 0, 0)
CRUST = (0x11, 0x11, 0x1b)
MANTLE = (0x18, 0x18, 0x25)
BLUE = (0x89, 0xb4, 0xfa)
LAVENDER = (0xb4, 0xbe, 0xfe)
SAPPHIRE = (0x74, 0xc7, 0xec)
PINK = (0xf5, 0xc2, 0xe7)
TEXT = (0xcd, 0xd6, 0xf4)
OVERLAY = (0x6c, 0x70, 0x86)

PALETTE = [
    TRANSPARENT,
    CRUST,
    MANTLE,
    BLUE,
    LAVENDER,
    SAPPHIRE,
    PINK,
    TEXT,
    OVERLAY,
]


def color_index(color):
    return PALETTE.index(color)


def draw_frame(frame_index):
    image = Image.new("P", (WIDTH, HEIGHT), 0)
    image.putpalette([channel for color in PALETTE for channel in color] + [0] * (768 - len(PALETTE) * 3))
    draw = ImageDraw.Draw(image)

    # Gentle bob: 1 px up/down on a 12-frame loop.
    bob = [0, 0, 1, 1, 1, 0, 0, -1, -1, -1, 0, 0][frame_index % FRAMES]
    blink = frame_index in (4, 5, 10)

    def rect(x1, y1, x2, y2, color):
        draw.rectangle([x1, y1 + bob, x2, y2 + bob], fill=color_index(color))

    # Ears (outline then fill).
    draw.polygon([(5, 14 + bob), (8, 5 + bob), (14, 12 + bob)], fill=color_index(SAPPHIRE))
    draw.polygon([(18, 12 + bob), (24, 5 + bob), (27, 14 + bob)], fill=color_index(SAPPHIRE))
    draw.polygon([(7, 12 + bob), (8, 8 + bob), (11, 12 + bob)], fill=color_index(PINK))
    draw.polygon([(21, 12 + bob), (24, 8 + bob), (25, 12 + bob)], fill=color_index(PINK))

    # Head outline and fill.
    draw.rounded_rectangle([4, 10 + bob, 28, 27 + bob], radius=7, fill=color_index(SAPPHIRE))
    draw.rounded_rectangle([5, 11 + bob, 27, 26 + bob], radius=6, fill=color_index(BLUE))

    # Forehead highlight and cheeks.
    rect(8, 13, 11, 13, LAVENDER)
    rect(9, 12, 10, 12, LAVENDER)
    rect(6, 20, 8, 21, PINK)
    rect(24, 20, 26, 21, PINK)

    # Eyes, nose and mouth.
    if blink:
        rect(10, 18, 12, 18, CRUST)
        rect(19, 18, 21, 18, CRUST)
    else:
        rect(10, 17, 12, 19, CRUST)
        rect(19, 17, 21, 19, CRUST)
        rect(10, 17, 10, 17, TEXT)
        rect(19, 17, 19, 17, TEXT)

    rect(15, 21, 16, 21, PINK)
    rect(15, 22, 15, 23, CRUST)
    rect(16, 22, 16, 22, CRUST)
    rect(14, 23, 14, 23, CRUST)
    rect(17, 23, 17, 23, CRUST)

    # A small twinkling sparkle beside the ear.
    sparkle_offsets = [(28, 6), (28, 5), (28, 6), (29, 6), (28, 6)]
    sx, sy = sparkle_offsets[frame_index % len(sparkle_offsets)]
    rect(sx, sy, sx, sy, TEXT)
    rect(sx - 1, sy, sx + 1, sy, LAVENDER)
    rect(sx, sy - 1, sx, sy + 1, LAVENDER)

    return image.resize((WIDTH * SCALE, HEIGHT * SCALE), Image.Resampling.NEAREST)


def main():
    frames = [draw_frame(index) for index in range(FRAMES)]
    frames[0].save(
        "Data/indicator.gif",
        save_all=True,
        append_images=frames[1:],
        duration=90,
        loop=0,
        transparency=0,
        disposal=2,
        optimize=False,
    )
    print("wrote Data/indicator.gif")


if __name__ == "__main__":
    main()
