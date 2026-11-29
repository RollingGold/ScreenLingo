package com.slingo.screenlingo;

import android.graphics.RectF;

final class ScreenLine {
    final String text;
    final RectF bounds;
    final String source;
    ScreenLine(String text, RectF bounds) { this(text, bounds, ""); }
    ScreenLine(String text, RectF bounds, String source) { this.text = text; this.bounds = bounds; this.source = source; }
}
