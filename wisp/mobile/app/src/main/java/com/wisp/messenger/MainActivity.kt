package com.wisp.messenger

import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.navigation.compose.rememberNavController
import com.wisp.messenger.api.WispApiClient
import com.wisp.messenger.ui.navigation.WispNavHost
import com.wisp.messenger.ui.theme.WispTheme
import com.wisp.messenger.util.SessionManager
import kotlinx.coroutines.launch

class MainActivity : ComponentActivity() {

    private lateinit var sessionManager: SessionManager
    private lateinit var apiClient: WispApiClient

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)

        sessionManager = SessionManager(applicationContext)
        apiClient = WispApiClient.create()

        setContent {
            WispTheme {
                val navController = rememberNavController()
                val coroutineScope = rememberCoroutineScope()
                val session by sessionManager.sessionFlow.collectAsState(initial = null)

                // Restore API client state from saved session
                LaunchedEffect(session) {
                    session?.let { s ->
                        if (s.baseUrl.isNotEmpty()) {
                            apiClient.setBaseUrl(s.baseUrl)
                        }
                    }
                }

                WispNavHostWithSessionSave(
                    navController = navController,
                    apiClient = apiClient,
                    sessionManager = sessionManager,
                    coroutineScope = coroutineScope
                )
            }
        }
    }
}

@Composable
private fun WispNavHostWithSessionSave(
    navController: androidx.navigation.NavHostController,
    apiClient: WispApiClient,
    sessionManager: SessionManager,
    coroutineScope: kotlinx.coroutines.CoroutineScope
) {
    val session by sessionManager.sessionFlow.collectAsState(initial = null)

    WispNavHost(
        navController = navController,
        apiClient = apiClient,
        sessionManager = sessionManager,
        onLoginSuccess = { baseUrl, auth ->
            coroutineScope.launch {
                sessionManager.saveSession(
                    baseUrl = baseUrl,
                    accessToken = auth.accessToken,
                    refreshToken = auth.refreshToken,
                    userId = auth.user.id,
                    username = auth.user.username,
                    nickname = auth.user.nickname
                )
                navController.navigate("chats") {
                    popUpTo("login") { inclusive = true }
                }
            }
        },
        onLogout = {
            coroutineScope.launch {
                sessionManager.clearSession()
                navController.navigate("login") {
                    popUpTo(0) { inclusive = true }
                }
            }
        }
    )
}
