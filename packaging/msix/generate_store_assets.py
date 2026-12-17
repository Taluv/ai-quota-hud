from pathlib import Path
from PIL import Image, ImageDraw, ImageFilter, ImageFont

BASE_DIR = Path(__file__).resolve().parent
ASSETS_DIR = BASE_DIR / "Assets"
ASSETS_DIR.mkdir(parents=True, exist_ok=True)


def lerp_color(c1, c2, t):
    return tuple(int(c1[i] + (c2[i] - c1[i]) * t) for i in range(len(c1)))


def draw_thick_arc(draw, bbox, start_deg, end_deg, width, color):
    """Draw a smooth anti-aliased thick arc with rounded endcaps (zero polyline notches)."""
    import math

    x0, y0, x1, y1 = bbox
    cx = (x0 + x1) / 2.0
    cy = (y0 + y1) / 2.0
    rx = (x1 - x0) / 2.0 - width / 2.0
    ry = (y1 - y0) / 2.0 - width / 2.0
    r_cap = width / 2.0

    steps = max(240, int(abs(end_deg - start_deg) * 6))
    for i in range(steps + 1):
        ang = math.radians(start_deg + (end_deg - start_deg) * (i / steps))
        px = cx + rx * math.cos(ang)
        py = cy + ry * math.sin(ang)
        draw.ellipse((px - r_cap, py - r_cap, px + r_cap, py + r_cap), fill=color)


def create_master_icon(size=1024, padded_bg=False):
    img = Image.new("RGBA", (size, size), (11, 17, 32, 255) if padded_bg else (0, 0, 0, 0))

    # 1. Rounded obsidian squircle base
    mask = Image.new("L", (size, size), 0)
    mask_draw = ImageDraw.Draw(mask)
    pad = int(size * 0.04) if not padded_bg else int(size * 0.06)
    radius = int(size * 0.22)
    mask_draw.rounded_rectangle((pad, pad, size - pad, size - pad), radius=radius, fill=255)

    bg = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    bg_draw = ImageDraw.Draw(bg)
    top_col = (14, 22, 40, 255)
    bot_col = (8, 12, 24, 255)
    for y in range(pad, size - pad):
        t = (y - pad) / max(1, (size - 2 * pad))
        col = lerp_color(top_col, bot_col, t)
        bg_draw.line((pad, y, size - pad, y), fill=col)

    # Subtle ambient radial glow in center
    glow = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    glow_draw = ImageDraw.Draw(glow)
    glow_draw.ellipse(
        (size * 0.16, size * 0.14, size * 0.84, size * 0.82),
        fill=(56, 189, 248, 36),
    )
    glow = glow.filter(ImageFilter.GaussianBlur(radius=size * 0.10))
    bg = Image.alpha_composite(bg, glow)
    bg.putalpha(mask)
    img = Image.alpha_composite(img, bg)

    # Crisp glass outer border
    rim = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    rim_draw = ImageDraw.Draw(rim)
    rim_draw.rounded_rectangle(
        (pad + 4, pad + 4, size - pad - 4, size - pad - 4),
        radius=radius - 3,
        outline=(56, 189, 248, 72),
        width=max(4, int(size * 0.012)),
    )
    img = Image.alpha_composite(img, rim)

    # 2. Concentric tri-color segmented quota gauge arcs
    cx, cy = size * 0.5, size * 0.51
    arcs_spec = [
        # (radius_frac, width_frac, fill_ratio, active_color, track_color)
        (0.355, 0.055, 0.82, (56, 189, 248, 255), (56, 189, 248, 42)),   # Cyan
        (0.270, 0.052, 0.68, (245, 158, 11, 255), (245, 158, 11, 42)),   # Amber
        (0.185, 0.048, 0.88, (16, 185, 129, 255), (16, 185, 129, 42)),   # Emerald
    ]

    # Soft bloom behind active arcs
    arc_glow = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    ag_draw = ImageDraw.Draw(arc_glow)
    start_angle = 135.0
    sweep_total = 270.0

    for r_frac, w_frac, ratio, active_col, _ in arcs_spec:
        r = size * r_frac
        w = max(8, int(size * w_frac))
        bbox = (cx - r, cy - r, cx + r, cy + r)
        draw_thick_arc(ag_draw, bbox, start_angle, start_angle + sweep_total * ratio, w + 8, (active_col[0], active_col[1], active_col[2], 70))

    arc_glow = arc_glow.filter(ImageFilter.GaussianBlur(radius=size * 0.025))
    img = Image.alpha_composite(img, arc_glow)

    arc_layer = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    al_draw = ImageDraw.Draw(arc_layer)
    for r_frac, w_frac, ratio, active_col, track_col in arcs_spec:
        r = size * r_frac
        w = max(6, int(size * w_frac))
        bbox = (cx - r, cy - r, cx + r, cy + r)
        draw_thick_arc(al_draw, bbox, start_angle, start_angle + sweep_total, w, track_col)
        draw_thick_arc(al_draw, bbox, start_angle, start_angle + sweep_total * ratio, w, active_col)

    img = Image.alpha_composite(img, arc_layer)

    # 3. Minimalist floating HUD pill bars in bottom center gap
    pill_layer = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    pl_draw = ImageDraw.Draw(pill_layer)
    pw = int(size * 0.34)
    ph = int(size * 0.13)
    px0 = int(cx - pw / 2)
    py0 = int(size * 0.72)
    pl_draw.rounded_rectangle(
        (px0, py0, px0 + pw, py0 + ph),
        radius=ph // 2,
        fill=(15, 23, 42, 245),
        outline=(148, 163, 184, 95),
        width=max(3, int(size * 0.008)),
    )

    dot_r = max(5, int(size * 0.021))
    dots = [
        (0.28, (56, 189, 248, 255)),
        (0.50, (245, 158, 11, 255)),
        (0.72, (16, 185, 129, 255)),
    ]
    d_cy = py0 + ph * 0.5
    for frac_x, dcol in dots:
        dx = px0 + pw * frac_x
        pl_draw.ellipse((dx - dot_r, d_cy - dot_r, dx + dot_r, d_cy + dot_r), fill=dcol)

    img = Image.alpha_composite(img, pill_layer)
    return img


def load_font(size, bold=True):
    candidates = [
        "C:/Windows/Fonts/segoeuib.ttf" if bold else "C:/Windows/Fonts/segoeui.ttf",
        "C:/Windows/Fonts/bahnschrift.ttf",
        "C:/Windows/Fonts/arialbd.ttf" if bold else "C:/Windows/Fonts/arial.ttf",
    ]
    for path in candidates:
        if Path(path).exists():
            return ImageFont.truetype(path, size=size)
    return ImageFont.load_default()


def create_wide_tile(w=620, h=300, include_text=True):
    scale = 2
    cw, ch = w * scale, h * scale
    canvas = Image.new("RGBA", (cw, ch), (11, 17, 32, 255))
    draw = ImageDraw.Draw(canvas)

    # Subtle ambient glow backdrop
    glow = Image.new("RGBA", (cw, ch), (0, 0, 0, 0))
    gd = ImageDraw.Draw(glow)
    gd.ellipse((cw * 0.05, -ch * 0.2, cw * 0.55, ch * 1.1), fill=(56, 189, 248, 34))
    gd.ellipse((cw * 0.50, ch * 0.1, cw * 0.98, ch * 1.2), fill=(16, 185, 129, 26))
    glow = glow.filter(ImageFilter.GaussianBlur(radius=ch * 0.22))
    canvas = Image.alpha_composite(canvas, glow)

    emblem = create_master_icon(size=512, padded_bg=False)
    if include_text:
        emb_size = int(ch * 0.66)
        emblem_resized = emblem.resize((emb_size, emb_size), Image.LANCZOS)
        canvas.alpha_composite(emblem_resized, (int(cw * 0.08), int((ch - emb_size) / 2)))

        td = ImageDraw.Draw(canvas)
        f_title = load_font(int(ch * 0.145), bold=True)
        f_sub = load_font(int(ch * 0.068), bold=False)

        tx = int(cw * 0.08 + emb_size + cw * 0.055)
        ty = int(ch * 0.30)
        td.text((tx, ty), "AI QUOTA HUD", font=f_title, fill=(248, 250, 252, 255))
        td.text((tx + 2, ty + int(ch * 0.18)), "REAL-TIME QUOTA MONITOR", font=f_sub, fill=(148, 163, 184, 255))

        # Three clean status bar accents below subtitle
        bar_y = ty + int(ch * 0.30)
        bars = [
            (0, 120, (56, 189, 248, 255)),
            (138, 100, (245, 158, 11, 255)),
            (256, 136, (16, 185, 129, 255)),
        ]
        for bx, bw, bcol in bars:
            td.rounded_rectangle((tx + bx, bar_y, tx + bx + bw, bar_y + 14), radius=7, fill=bcol)
    else:
        emb_size = int(ch * 0.72)
        emblem_resized = emblem.resize((emb_size, emb_size), Image.LANCZOS)
        canvas.alpha_composite(emblem_resized, (int((cw - emb_size) / 2), int((ch - emb_size) / 2)))

    return canvas.resize((w, h), Image.LANCZOS)


def main():
    master = create_master_icon(size=1024, padded_bg=False)

    square_outputs = {
        "StoreLogo.png": 50,
        "StoreLogo.scale-200.png": 100,
        "Square44x44Logo.png": 44,
        "Square44x44Logo.scale-200.png": 88,
        "Square44x44Logo.targetsize-48.png": 48,
        "Square44x44Logo.altform-unplated_targetsize-48.png": 48,
        "Square150x150Logo.png": 150,
        "Square150x150Logo.scale-200.png": 300,
        "StoreIcon-300x300.png": 300,
    }

    for fname, px in square_outputs.items():
        resized = master.resize((px, px), Image.LANCZOS)
        resized.save(ASSETS_DIR / fname, "PNG")
        print(f"Saved {fname} ({px}x{px})")

    wide_200 = create_wide_tile(620, 300, include_text=True)
    wide_200.save(ASSETS_DIR / "Wide310x150Logo.scale-200.png", "PNG")
    wide_200.resize((310, 150), Image.LANCZOS).save(ASSETS_DIR / "Wide310x150Logo.png", "PNG")
    print("Saved Wide310x150Logo.png & Wide310x150Logo.scale-200.png")

    splash = create_wide_tile(620, 300, include_text=False)
    splash.save(ASSETS_DIR / "SplashScreen.png", "PNG")
    print("Saved SplashScreen.png (620x300)")

    ico_path = ASSETS_DIR / "AIQuotaHUD.ico"
    master.save(
        ico_path,
        format="ICO",
        sizes=[(16, 16), (32, 32), (48, 48), (64, 64), (256, 256)],
    )
    print(f"Saved {ico_path}")


if __name__ == "__main__":
    main()
