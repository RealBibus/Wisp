package com.wisp.util;

/** Unicode-safe text helpers. */
public final class TextUtils {

    private TextUtils() {
    }

    /**
     * Truncates {@code s} to at most {@code maxCodePoints} code points, appending "…"
     * when the text had to be cut. Never splits a surrogate pair, so emoji and other
     * supplementary characters stay intact.
     */
    public static String truncate(String s, int maxCodePoints) {
        if (s == null) {
            return null;
        }
        if (maxCodePoints < 1) {
            return "";
        }
        int count = s.codePointCount(0, s.length());
        if (count <= maxCodePoints) {
            return s;
        }
        int end = s.offsetByCodePoints(0, maxCodePoints - 1);
        return s.substring(0, end) + "…";
    }
}
