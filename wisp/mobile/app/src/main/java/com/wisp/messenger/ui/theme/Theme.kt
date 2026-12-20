package com.wisp.messenger.ui.theme

import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable

private val LightColorScheme = lightColorScheme(
    primary = LightPrimary,
    onPrimary = LightPrimaryForeground,
    primaryContainer = LightAccentSoft,
    onPrimaryContainer = LightAccent,
    secondary = LightAccent,
    onSecondary = LightPrimaryForeground,
    secondaryContainer = LightAccentSoft,
    onSecondaryContainer = LightAccent,
    tertiary = LightFavorites,
    onTertiary = LightPrimaryForeground,
    background = LightBg,
    onBackground = LightText,
    surface = LightSurface,
    onSurface = LightText,
    surfaceVariant = LightSurfaceHover,
    onSurfaceVariant = LightMuted,
    surfaceTint = LightAccent,
    outline = LightBorderStrong,
    outlineVariant = LightBorder,
    error = LightDanger,
    onError = LightPrimaryForeground,
    errorContainer = LightDangerSoft,
    onErrorContainer = LightDanger
)

private val DarkColorScheme = darkColorScheme(
    primary = DarkPrimary,
    onPrimary = DarkPrimaryForeground,
    primaryContainer = DarkAccentSoft,
    onPrimaryContainer = DarkAccent,
    secondary = DarkAccent,
    onSecondary = DarkPrimaryForeground,
    secondaryContainer = DarkAccentSoft,
    onSecondaryContainer = DarkAccent,
    tertiary = DarkFavorites,
    onTertiary = DarkPrimaryForeground,
    background = DarkBg,
    onBackground = DarkText,
    surface = DarkSurface,
    onSurface = DarkText,
    surfaceVariant = DarkSurfaceHover,
    onSurfaceVariant = DarkMuted,
    surfaceTint = DarkAccent,
    outline = DarkBorderStrong,
    outlineVariant = DarkBorder,
    error = DarkDanger,
    onError = DarkPrimaryForeground,
    errorContainer = DarkDangerSoft,
    onErrorContainer = DarkDanger
)

@Composable
fun WispTheme(
    darkTheme: Boolean = isSystemInDarkTheme(),
    content: @Composable () -> Unit
) {
    val colorScheme = if (darkTheme) DarkColorScheme else LightColorScheme

    MaterialTheme(
        colorScheme = colorScheme,
        typography = WispTypography,
        content = content
    )
}
