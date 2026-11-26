"""Render an archival icon design to a supplied path using Pillow and NumPy."""

from pathlib import Path
import argparse
import math

import numpy as np
from PIL import Image, ImageColor, ImageDraw, ImageFilter


SIZES = (16, 20, 24, 32, 40, 48, 64, 96, 128, 256)


def colors(value, stops):
    rgb = np.array([ImageColor.getrgb(color) for _, color in stops])
    positions = [position for position, _ in stops]
    return np.stack([np.interp(value, positions, component) for component in rgb.T],
                    axis=-1).astype(np.uint8)


def render(size):
    # Each target has its own composition. Keep the separation between the data
    # platters and the read head at least a pixel wide in a notification-area icon.
    side = min(768, max(256, size * 4))
    scale = side / 256
    small = size <= 24
    im = Image.new("RGBA", (side, side))
    draw = ImageDraw.Draw(im)
    Y, X = np.mgrid[0:side, 0:side] / scale
    cx, cy, rx, ry = 126, 78, 112, 53

    def xy(points):
        return [(round(x * scale), round(y * scale)) for x, y in points]

    def elbox(x, y, w, h):
        return xy(((x-w, y-h), (x+w, y+h)))

    def ellipse(x, y, w, h, fill, stroke=None, width=1):
        draw.ellipse(elbox(x, y, w, h), fill, stroke, max(1, round(scale*width)))

    def polygon(points, fill):
        draw.polygon(xy(points), fill)

    def arc(y, w=rx, h=ry):
        return [(cx+w*math.cos(i*math.pi/100), y+h*math.sin(i*math.pi/100))
                for i in range(101)]

    def band(top, bottom, radius, paint):
        points = xy(arc(top, radius) + arc(bottom, radius)[::-1])
        if isinstance(paint, str):
            draw.polygon(points, paint)
        else:
            mask = Image.new("L", im.size)
            ImageDraw.Draw(mask).polygon(points, 255)
            im.paste(paint, (0, 0), mask)

    if not small:
        shadow = Image.new("RGBA", im.size)
        ImageDraw.Draw(shadow).ellipse(elbox(cx+2, 204, 103, 28), (7, 23, 46, 65))
        im.alpha_composite(shadow.filter(ImageFilter.GaussianBlur(4.0 * scale)))

    wall = Image.fromarray(colors((X-cx+rx)/(2*rx), [
        (0, "#244a74"), (.09, "#3778bb"), (.28, "#508ed3"), (.62, "#326cae"),
        (.82, "#234b7b"), (1, "#172d4a")]))
    wall_top = Image.fromarray(colors((X-cx+rx)/(2*rx), [
        (0, "#376596"), (.15, "#5594d0"), (.35, "#75ade0"), (.60, "#4a8ac5"),
        (.84, "#2c5e95"), (1, "#203e62")]))

    # Cut the two recesses into the silhouette as well as the light-facing front.
    # Drawing each tier separately gives a recognisable database outline in monochrome.
    ellipse(cx, 167, rx, ry, "#22394e")
    band(165, 174, rx, "#1d344d")
    band(143, 171, rx, wall)
    band(140, 146, rx, wall_top)
    band(134, 142, rx-5, "#172f49")
    band(111, 136, rx, wall)
    band(108, 115, rx, wall_top)
    band(102, 109, rx-5, "#172f49")
    band(77, 104, rx, wall)
    band(76, 81, rx, wall_top)
    if small:
        # Reserve a full dark pixel for each separator. At 16px thin polished
        # bevels merge into the body; fill those pixels with unbroken metal.
        band(97, 112, rx, "#103953")
        band(112, 123, rx, wall_top)
        band(134, 149, rx, "#103953")
        band(149, 158, rx, wall_top)
    ellipse(cx, cy, rx, ry, "#233f5f", "#a4bad0", 1.4)

    # The top is a machined hard-disk platter with anisotropic metallic reflections.
    ax = (X-cx)/rx
    ay = (Y-cy)/ry
    angle = np.arctan2(ay, ax)
    reflection = (.51 + .22*np.cos(2*angle+.9) + .12*np.cos(4*angle-1.0)
                  - .06*ax - .08*ay)
    steel = Image.fromarray(colors(reflection, [
        (.04, "#82a0bb"), (.32, "#a2b8ca"), (.53, "#c8d6df"),
        (.72, "#e5eff2"), (.90, "#f6faf9")]))
    topmask = Image.new("L", im.size)
    ImageDraw.Draw(topmask).ellipse(elbox(cx, cy-1, rx-5, ry-4), 255)
    im.paste(steel, (0, 0), topmask)
    if size >= 40:
        for radius, stroke in [(0.84, "#b3c4d0"), (.79, "#cad7e1")]:
            ellipse(cx, cy-1, rx*radius, ry*radius, None, stroke, 1)
        ellipse(cx, cy-1, 40, 18, None, "#a4b8c9", 1.2)
    ellipse(cx, cy+1, 26 if small else 23, 13, "#536f8b")
    ellipse(cx, cy-2, 20, 10, "#d9e4ea")
    ellipse(cx, cy-2, 10 if not small else 13, 6, "#263d51")

    # Read/write arm, pivot and head. Its asymmetric graphite shape differentiates
    # the icon from an ordinary database cylinder.
    polygon([(146,79),(158,80),(203,101),(211,115),(197,122),(148,91)], "#687e90")
    polygon([(144,76),(157,76),(206,98),(217,108),(204,119),(192,114),(151,88)],
            "#23364b")
    polygon([(151,78),(159,79),(204,99),(201,105),(184,101)], "#536f85")
    ellipse(204, 106, 15 if not small else 17, 11, "#1c3248")
    ellipse(204, 103, 12, 8, "#8098ac")
    ellipse(204, 103, 6, 4, "#2a4055")
    if size <= 20:
        ellipse(cx, cy-2, 15, 9, "#203749")
        polygon([(146,75),(159,76),(209,98),(209,116),(190,113),(147,87)],
                "#243e51")
    if size >= 40:
        draw.line(xy([(144,77),(151,77),(156,81)]), "#f0f7fa", max(1,round(1.5*scale)))

    return im.resize((size, size), Image.Resampling.LANCZOS)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path, help="Destination for the rendered ICO")
    target = parser.parse_args().output
    frames = [render(size) for size in SIZES]
    frames[-1].save(target, append_images=frames[:-1],
                    sizes=[(size, size) for size in SIZES], format="ICO")
