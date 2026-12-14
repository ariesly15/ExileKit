"""One-shot helper: replace hardcoded theme colors with DynamicResource semantic brushes.
Preserves semantic colors (price up/down, risk dialog, card-change marks) by exact-file allowlist.
"""
import os

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))

# Files that carry theme colors (UiKit + MainWindow + dialogs), excluding risk dialog
TARGETS = [
    "Styles/UiKit.xaml",
    "MainWindow.xaml",
    "Views/BeastConfigDialog.xaml",
    "Views/PreviewDialog.xaml",
    "Views/PriceDialog.xaml",
    "Views/ReleaseSettingsView.xaml",
    "Views/ResultDialog.xaml",
    "Views/SkillConfigDialog.xaml",
    "Views/WriteBusyView.xaml",
]

# Preserve: legend/category colors used to distinguish game item kinds
PRESERVE_LITERAL = {
    "#F26699", "#F28C1A", "#8C008C", "#3373F2",  # legend dots in MainWindow
    "#F59E0B",  # warning amber
}

# Map old hardcoded hex -> semantic brush key
RED = {
    "#C62828": "AccentBrush",
    "#D32F2F": "AccentHover",
    "#A91F1F": "AccentPressed",
    "#FCEBEB": "AccentSoftBrush",
    "#FDECEC": "AccentSoftBrush",
    "#F3C1C1": "LinkSoftBrush",  # text selection tint -> use accent soft
}
BLUE = {
    "#1E63B8": "LinkDeepBrush",
    "#2C6FCC": "LinkDeepBrush",
    "#3480E3": "LinkDeepBrush",
    "#1D5FB0": "LinkDeepBrush",
    "#14508F": "LinkDeepBrush",
    "#185FA5": "LinkDeepBrush",
    "#E8F1FB": "LinkSoftBrush",
    "#EAF1FB": "LinkSoftBrush",
    "#C9DFF6": "LinkSoftBrush",
    "#BFD8F3": "LinkSoftBrush",
    "#C2DCF7": "LinkSoftBrush",
    "#A8CBEE": "LinkSoftBrush",
    "#D3E7FA": "LinkSoftBrush",
    "#E5F0FB": "LinkSoftBrush",
    "#EEF5FC": "LinkSoftBrush",
    "#EAF2FC": "LinkSoftBrush",
    "#DCEBFA": "LinkSoftBrush",
}
NEUTRAL = {
    "#9AA0A6": "MutedText",
    "#9CA3AF": "MutedText",
    "#B0B4BB": "MutedText",
    "#8C929E": "MutedText",
    "#5B6472": "MutedText",
    "#6B7280": "SecondaryText",
    "#4B5563": "SecondaryText",
    "#374151": "SecondaryText",
    "#1F2937": "TextMain",
    "#3A3D44": "TextMain",
    "#E4E6EA": "CardStroke",
    "#E6E9EE": "CardStroke",
    "#D4D7DC": "CtrlStroke",
    "#B9BEC6": "CtrlStrokeHover",
    "#B7BBC1": "CtrlStrokeHover",
    "#B7BDC6": "CtrlStrokeHover",
    "#A8AEB8": "CtrlStrokeHover",
    "#F7F8FA": "SurfaceAltBrush",
    "#F6F7F9": "SurfaceAltBrush",
    "#F1F3F6": "SurfaceAltBrush",
    "#F1F2F4": "SurfaceAltBrush",
    "#ECEEF1": "SurfaceAltBrush",
    "#EDEEF0": "SurfaceAltBrush",
    "#EDEFF3": "SurfaceAltBrush",
    "#F2F5F9": "SurfaceAltBrush",
    "#F5F6F8": "SurfaceAltBrush",
    "#FAFAFB": "SurfaceAltBrush",
    "#E3E6EB": "SurfaceAltBrush",
    "#F4F5F7": "AppBgBrush",
    "#F7F8FA": "SurfaceAltBrush",
}

MAPPING = {}
for d in (RED, BLUE, NEUTRAL):
    MAPPING.update(d)


def pct_lines(text):
    """Protect XML comments from replacement (options text inside comments)."""
    parts = text.split("-->")
    out = []
    for i, p in enumerate(parts):
        if i % 2 == 0:
            idx = p.rfind("<!--")
            if idx >= 0:
                out.append(p[:idx])
                out.append(p[idx:])
            else:
                out.append(p)
        else:
            out.append(p)
    return "-->".join(out)


def convert(text):
    # White backgrounds -> CardBgBrush (only Background="White" attribute form)
    text = text.replace('Background="White"', 'Background="{DynamicResource CardBgBrush}"')
    # Enumerate each literal and replace with DynamicResource
    for hexv, key in MAPPING.items():
        if hexv in PRESERVE_LITERAL:
            continue
        text = text.replace('="' + hexv + '"', '="{DynamicResource ' + key + '}"')
        text = text.replace("='" + hexv + "'", "='{DynamicResource " + key + "}'")
    return text


changed = []
for rel in TARGETS:
    path = os.path.join(ROOT, rel)
    with open(path, "r", encoding="utf-8", newline="") as f:
        raw = f.read()
    # Keep ASCII + CRLF: read normalized, write with \r\n
    norm = raw.replace("\r\n", "\n")
    new = convert(norm)
    if new != norm:
        # preserve original newline style
        out = new.replace("\n", "\r\n") if "\r\n" in raw else new
        with open(path, "w", encoding="utf-8", newline="") as f:
            f.write(out)
        changed.append(rel)

print("changed:", ", ".join(changed))
