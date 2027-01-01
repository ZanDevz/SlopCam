package com.rznteam.slopcam

/**
 * The looks a photo can have, in the order the PC counts them. The PC gives them to the photo, this shows them live. Both make
 * the same matrix from the same settings, so a change here belongs into Look.cs and PhotoLook.swift too.
 */
enum class PhotoLook(
    val title: String, private val saturation: Double = 1.0, private val contrast: Double = 1.0, private val light: Double = 0.0,
    private val red: Double = 1.0, private val green: Double = 1.0, private val blue: Double = 1.0,
) {
    ORIGINAL("Original"),
    VIVID("Vivid", 1.35, 1.12, 0.01), VIVID_WARM("Vivid Warm", 1.35, 1.12, 0.01, 1.07, 1.01, 0.88), VIVID_COOL("Vivid Cool", 1.35, 1.12, 0.01, 0.92, 1.0, 1.1),
    DRAMATIC("Dramatic", 0.82, 1.32, -0.05), DRAMATIC_WARM("Dramatic Warm", 0.82, 1.32, -0.05, 1.08, 1.0, 0.86), DRAMATIC_COOL("Dramatic Cool", 0.82, 1.32, -0.05, 0.9, 0.99, 1.1),
    MONO("Mono", 0.0, 1.06, 0.01), SILVERTONE("Silvertone", 0.0, 1.28, 0.05), NOIR("Noir", 0.0, 1.65, -0.07);

    /** Three rows, for red, green and blue: shares of red, green and blue, and what is added, for colours from 0 to 1. */
    fun matrix(): DoubleArray {
        val grey = doubleArrayOf(0.2126, 0.7152, 0.0722); val tint = doubleArrayOf(red, green, blue)
        return DoubleArray(12) { i ->
            val row = i / 4; val c = i % 4
            if (c == 3) tint[row] * (0.5 - 0.5 * contrast + light)
            else tint[row] * contrast * (grey[c] * (1 - saturation) + if (row == c) saturation else 0.0)
        }
    }

    /** The same the way Android wants it: colours from 0 to 255, and a row that leaves the opacity alone. */
    fun forAndroid(): FloatArray {
        val m = matrix(); val out = FloatArray(20)
        for (row in 0..2) { for (c in 0..2) out[row * 5 + c] = m[row * 4 + c].toFloat(); out[row * 5 + 4] = (m[row * 4 + 3] * 255).toFloat() }
        out[18] = 1f
        return out
    }
}
