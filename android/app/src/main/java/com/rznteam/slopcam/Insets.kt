package com.rznteam.slopcam

import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.WindowInsetsSides
import androidx.compose.foundation.layout.only
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier

// Keeps controls clear of the camera hole and the gesture bar.
@Composable fun Modifier.safeTop() = windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Top))
@Composable fun Modifier.safeBottom() = windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Bottom))
