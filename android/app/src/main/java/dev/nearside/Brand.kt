package dev.nearside

import android.graphics.Canvas
import android.graphics.ColorFilter
import android.graphics.Paint
import android.graphics.PixelFormat
import android.graphics.drawable.Drawable

/** Nearside's colours: graphite, and brick red as the one accent (vault/writing-and-design.md). */
object Brand {
    const val BRICK = 0xFF9E3A28.toInt()
    const val BRICK_DEEP = 0xFF772B1E.toInt()
    const val SKY = 0xFF1F1F23.toInt()
}

/**
 * The Nearside wallpaper: a graphite sky with a brick horizon (a large disc rising from the bottom,
 * with a darker rim). Flat colours, no gradient; the same picture as the website and the Mac's.
 */
class WallpaperDrawable : Drawable() {
    private val paint = Paint(Paint.ANTI_ALIAS_FLAG)

    override fun draw(canvas: Canvas) {
        val b = bounds
        val w = b.width().toFloat()
        val h = b.height().toFloat()
        val radius = maxOf(w, h) * 1.2f
        val rim = maxOf(w, h) * 0.05f
        val cx = b.left + w * 0.68f
        val cy = b.top + h * 0.70f + radius // the horizon's top at 70% down
        canvas.drawColor(Brand.SKY)
        paint.color = Brand.BRICK_DEEP
        canvas.drawCircle(cx, cy, radius, paint)
        paint.color = Brand.BRICK
        canvas.drawCircle(cx, cy, radius - rim, paint)
    }

    override fun setAlpha(alpha: Int) { paint.alpha = alpha }
    override fun setColorFilter(colorFilter: ColorFilter?) { paint.colorFilter = colorFilter }
    @Deprecated("Deprecated in Java")
    override fun getOpacity() = PixelFormat.OPAQUE
}
