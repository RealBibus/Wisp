package com.wisp.messenger.ui.screens.login

import android.content.Intent
import android.net.Uri
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.wisp.messenger.R
import com.wisp.messenger.api.WispApiClient
import com.wisp.messenger.api.models.AuthResponse
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import java.time.Instant

private enum class LoginBusy { NONE, TOKEN, GITHUB, TELEGRAM }

@Composable
fun LoginScreen(
    apiClient: WispApiClient,
    initialBaseUrl: String = "",
    onLoginSuccess: (baseUrl: String, auth: AuthResponse) -> Unit,
    modifier: Modifier = Modifier
) {
    val context = LocalContext.current
    val colors = MaterialTheme.colorScheme

    var baseUrl by remember { mutableStateOf(initialBaseUrl.ifEmpty { WispApiClient.DEFAULT_BASE_URL }) }
    var serverToken by remember { mutableStateOf("") }
    var busy by remember { mutableStateOf(LoginBusy.NONE) }
    var statusText by remember { mutableStateOf<String?>(null) }
    var statusIsError by remember { mutableStateOf(false) }
    val scrollState = rememberScrollState()
    val coroutineScope = rememberCoroutineScope()

    fun setStatus(message: String, isError: Boolean) {
        statusText = message
        statusIsError = isError
    }

    fun openBrowser(url: String) {
        val intent = Intent(Intent.ACTION_VIEW, Uri.parse(url))
        context.startActivity(intent)
    }

    Column(
        modifier = modifier
            .fillMaxSize()
            .verticalScroll(scrollState)
            .padding(horizontal = 40.dp, vertical = 24.dp),
        horizontalAlignment = Alignment.CenterHorizontally
    ) {
        // Logo (matches desktop 72x72, left-aligned)
        Icon(
            painter = painterResource(R.drawable.ic_wisp_logo),
            contentDescription = "Wisp logo",
            modifier = Modifier
                .size(72.dp)
                .align(Alignment.Start),
            tint = Color.Unspecified
        )
        Spacer(modifier = Modifier.height(18.dp))

        // Welcome title
        Text(
            text = "Welcome",
            style = MaterialTheme.typography.headlineMedium.copy(
                fontSize = 27.sp,
                fontWeight = FontWeight.SemiBold
            ),
            color = colors.onBackground,
            modifier = Modifier.align(Alignment.Start)
        )
        // Subtitle
        Text(
            text = "A local messenger for you and your friends.",
            style = MaterialTheme.typography.bodyMedium,
            color = colors.onSurfaceVariant,
            modifier = Modifier
                .align(Alignment.Start)
                .padding(top = 8.dp)
        )

        Spacer(modifier = Modifier.height(30.dp))

        // GitHub button (primary, 240dp wide, centered)
        Button(
            onClick = {
                if (busy != LoginBusy.NONE) return@Button
                busy = LoginBusy.GITHUB
                setStatus("Opening GitHub…", false)
                coroutineScope.launch {
                    try {
                        val start = apiClient.githubStart()
                        if (start.authorizeUrl.isBlank() || start.state.isBlank()) {
                            setStatus("Server returned an invalid GitHub sign-in response.", true)
                            return@launch
                        }
                        openBrowser(start.authorizeUrl)
                        setStatus("Confirm the sign-in in your browser. Waiting…", false)
                        val expiresAt = runCatching { Instant.parse(start.expiresAt) }.getOrNull()
                        while (true) {
                            delay(1500)
                            if (expiresAt != null && Instant.now().isAfter(expiresAt)) break
                            val poll = apiClient.githubPoll(start.state)
                            if (poll.status.equals("ready", ignoreCase = true) && poll.auth != null) {
                                apiClient.saveAuthResponse(poll.auth)
                                onLoginSuccess(apiClient.baseUrl, poll.auth)
                                return@launch
                            }
                            if (poll.status.equals("expired", ignoreCase = true)) break
                        }
                        setStatus("GitHub sign-in timed out. Try again.", true)
                    } catch (e: CancellationException) {
                        throw e
                    } catch (e: Exception) {
                        setStatus(e.message ?: "GitHub sign-in failed", true)
                    } finally {
                        busy = LoginBusy.NONE
                    }
                }
            },
            enabled = busy == LoginBusy.NONE,
            modifier = Modifier
                .width(240.dp)
                .height(40.dp),
            shape = RoundedCornerShape(10.dp),
            colors = ButtonDefaults.buttonColors(
                containerColor = colors.primary,
                contentColor = colors.onPrimary
            )
        ) {
            Icon(
                painter = painterResource(R.drawable.ic_github),
                contentDescription = null,
                modifier = Modifier.size(16.dp),
                tint = colors.onPrimary
            )
            Spacer(modifier = Modifier.width(10.dp))
            Text(
                text = "Continue with GitHub",
                style = MaterialTheme.typography.labelLarge,
                fontWeight = FontWeight.SemiBold
            )
        }

        Spacer(modifier = Modifier.height(10.dp))

        // Telegram button (primary, 240dp wide, centered)
        Button(
            onClick = {
                if (busy != LoginBusy.NONE) return@Button
                busy = LoginBusy.TELEGRAM
                setStatus("Opening Telegram…", false)
                coroutineScope.launch {
                    try {
                        val start = apiClient.telegramStart()
                        if (start.link.isBlank() || start.state.isBlank()) {
                            setStatus("Server returned an invalid Telegram sign-in response.", true)
                            return@launch
                        }
                        openBrowser(start.link)
                        setStatus("Press START in Telegram. Waiting…", false)
                        val expiresAt = runCatching { Instant.parse(start.expiresAt) }.getOrNull()
                        while (true) {
                            delay(1500)
                            if (expiresAt != null && Instant.now().isAfter(expiresAt)) break
                            val poll = apiClient.telegramPoll(start.state)
                            if (poll.status.equals("ready", ignoreCase = true) && poll.auth != null) {
                                apiClient.saveAuthResponse(poll.auth)
                                onLoginSuccess(apiClient.baseUrl, poll.auth)
                                return@launch
                            }
                            if (poll.status.equals("expired", ignoreCase = true)) break
                        }
                        setStatus("Telegram sign-in timed out. Try again.", true)
                    } catch (e: CancellationException) {
                        throw e
                    } catch (e: Exception) {
                        setStatus(e.message ?: "Telegram sign-in failed", true)
                    } finally {
                        busy = LoginBusy.NONE
                    }
                }
            },
            enabled = busy == LoginBusy.NONE,
            modifier = Modifier
                .width(240.dp)
                .height(40.dp),
            shape = RoundedCornerShape(10.dp),
            colors = ButtonDefaults.buttonColors(
                containerColor = colors.primary,
                contentColor = colors.onPrimary
            )
        ) {
            Icon(
                painter = painterResource(R.drawable.ic_telegram),
                contentDescription = null,
                modifier = Modifier.size(16.dp)
            )
            Spacer(modifier = Modifier.width(10.dp))
            Text(
                text = "Continue with Telegram",
                style = MaterialTheme.typography.labelLarge,
                fontWeight = FontWeight.SemiBold
            )
        }

        // Divider with "or use a server token"
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .padding(vertical = 22.dp),
            verticalAlignment = Alignment.CenterVertically
        ) {
            HorizontalDivider(
                modifier = Modifier.weight(1f),
                color = colors.outlineVariant,
                thickness = 1.dp
            )
            Text(
                text = "or use a server token",
                style = MaterialTheme.typography.bodySmall,
                color = colors.onSurfaceVariant,
                modifier = Modifier.padding(horizontal = 10.dp)
            )
            HorizontalDivider(
                modifier = Modifier.weight(1f),
                color = colors.outlineVariant,
                thickness = 1.dp
            )
        }

        // Server URL label + field (needed on mobile; desktop uses env var)
        Text(
            text = "Server URL",
            style = MaterialTheme.typography.labelSmall.copy(fontWeight = FontWeight.SemiBold),
            color = colors.onSurfaceVariant,
            modifier = Modifier
                .fillMaxWidth()
                .align(Alignment.Start)
                .padding(bottom = 6.dp)
        )
        OutlinedTextField(
            value = baseUrl,
            onValueChange = { baseUrl = it },
            placeholder = { Text("http://192.168.1.100:8080") },
            singleLine = true,
            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri),
            modifier = Modifier.fillMaxWidth(),
            shape = RoundedCornerShape(10.dp),
            enabled = busy == LoginBusy.NONE,
            textStyle = MaterialTheme.typography.bodyMedium
        )

        Spacer(modifier = Modifier.height(12.dp))

        // Server token label + field
        Text(
            text = "Server token",
            style = MaterialTheme.typography.labelSmall.copy(fontWeight = FontWeight.SemiBold),
            color = colors.onSurfaceVariant,
            modifier = Modifier
                .fillMaxWidth()
                .align(Alignment.Start)
                .padding(bottom = 6.dp)
        )
        OutlinedTextField(
            value = serverToken,
            onValueChange = { serverToken = it },
            placeholder = { Text("WISP-XXXXXXXXXXXX") },
            singleLine = true,
            enabled = busy == LoginBusy.NONE,
            textStyle = MaterialTheme.typography.bodyMedium.copy(
                fontFamily = FontFamily.Monospace
            ),
            modifier = Modifier.fillMaxWidth(),
            shape = RoundedCornerShape(10.dp)
        )

        Spacer(modifier = Modifier.height(12.dp))

        // Sign in with token button (secondary/outlined, 240dp wide, centered)
        OutlinedButton(
            onClick = {
                if (busy != LoginBusy.NONE) return@OutlinedButton
                if (baseUrl.isBlank() || serverToken.isBlank()) {
                    setStatus("Enter server URL and token.", true)
                    return@OutlinedButton
                }
                busy = LoginBusy.TOKEN
                setStatus("Signing in…", false)
                coroutineScope.launch {
                    try {
                        apiClient.setBaseUrl(baseUrl)
                        val auth = apiClient.loginWithToken(serverToken)
                        onLoginSuccess(apiClient.baseUrl, auth)
                    } catch (e: CancellationException) {
                        throw e
                    } catch (e: Exception) {
                        setStatus(e.message ?: "Sign-in failed", true)
                    } finally {
                        busy = LoginBusy.NONE
                    }
                }
            },
            enabled = busy == LoginBusy.NONE,
            modifier = Modifier
                .width(240.dp)
                .height(40.dp),
            shape = RoundedCornerShape(10.dp),
            colors = ButtonDefaults.outlinedButtonColors(
                contentColor = colors.onBackground
            )
        ) {
            if (busy == LoginBusy.TOKEN) {
                CircularProgressIndicator(
                    modifier = Modifier.size(16.dp),
                    color = colors.onBackground,
                    strokeWidth = 2.dp
                )
            } else {
                Text(
                    text = "Sign in with token",
                    style = MaterialTheme.typography.labelLarge,
                    fontWeight = FontWeight.SemiBold
                )
            }
        }

        // Status text
        statusText?.let { message ->
            Text(
                text = message,
                style = MaterialTheme.typography.bodySmall,
                color = if (statusIsError) colors.error else colors.onSurfaceVariant,
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(top = 12.dp),
                textAlign = TextAlign.Center
            )
        }

        Spacer(modifier = Modifier.weight(1f))

        // Bottom hint
        Text(
            text = "The token is issued by your server admin and stored encrypted on this device.",
            style = MaterialTheme.typography.bodySmall,
            color = colors.onSurfaceVariant.copy(alpha = 0.6f),
            textAlign = TextAlign.Center,
            modifier = Modifier
                .fillMaxWidth()
                .padding(top = 24.dp)
        )
    }
}
