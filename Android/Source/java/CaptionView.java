package com.slingo.screenlingo;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Paint;
import android.graphics.RectF;
import android.text.Layout;
import android.text.StaticLayout;
import android.text.TextPaint;
import android.text.TextUtils;
import android.view.View;

import java.util.Collections;
import java.util.List;

final class CaptionView extends View {
    private final TextPaint text = new TextPaint(Paint.ANTI_ALIAS_FLAG | Paint.SUBPIXEL_TEXT_FLAG);
    private final Paint fill = new Paint();
    private List<ScreenLine> captions = Collections.emptyList();
    private List<ScreenLine> originals = Collections.emptyList();
    private int sourceWidth = 1, sourceHeight = 1;

    CaptionView(Context context) {
        super(context);
        setImportantForAccessibility(View.IMPORTANT_FOR_ACCESSIBILITY_NO);
        text.setColor(0xfffae3f3);
        fill.setColor(0xff120d16);
    }

    void setCaptions(List<ScreenLine> lines, List<ScreenLine> sources, int width, int height) {
        captions = lines;
        originals = sources;
        sourceWidth = Math.max(1, width);
        sourceHeight = Math.max(1, height);
        invalidate();
    }

    @Override protected void onDraw(Canvas canvas) {
        super.onDraw(canvas);
        canvas.save();
        canvas.scale((float)getWidth() / sourceWidth, (float)getHeight() / sourceHeight);
        for (ScreenLine caption : captions) {
            RectF bounds = caption.bounds;
            float left = Math.max(0, bounds.left - 3);
            float top = Math.max(0, bounds.top - 2);
            float bottom = Math.min(sourceHeight, bounds.bottom + 2);
            float limit = Math.min(sourceWidth, bounds.right + Math.max(24, bounds.width()));
            for (ScreenLine original : originals) {
                RectF next = original.bounds;
                if (next.left >= bounds.right && next.top < bounds.bottom && next.bottom > bounds.top)
                    limit = Math.max(bounds.right, Math.min(limit, next.left - 3));
            }
            text.setTextSize(Math.max(8, bounds.height() * .88f));
            float desired = Math.max(bounds.right + 3, left + text.measureText(caption.text) + 8);
            float right = Math.min(limit, desired);
            if (right - left < 8 || bottom <= top) continue;
            int width = (int)(right - left - 6);
            float measured = text.measureText(caption.text);
            if (measured > width) text.setTextSize(Math.max(8, text.getTextSize() * width / measured));
            StaticLayout layout = StaticLayout.Builder.obtain(caption.text, 0, caption.text.length(), text, width)
                .setAlignment(Layout.Alignment.ALIGN_NORMAL).setIncludePad(false).setMaxLines(1)
                .setEllipsize(TextUtils.TruncateAt.END).build();
            canvas.drawRect(left, top, right, bottom, fill);
            canvas.save();
            canvas.clipRect(left, top, right, bottom);
            canvas.translate(left + 3, top + (bottom - top - layout.getHeight()) / 2);
            layout.draw(canvas);
            canvas.restore();
        }
        canvas.restore();
    }
}
