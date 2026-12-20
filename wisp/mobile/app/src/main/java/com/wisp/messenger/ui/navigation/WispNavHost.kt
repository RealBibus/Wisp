package com.wisp.messenger.ui.navigation

import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.ui.Modifier
import androidx.navigation.NavHostController
import androidx.navigation.NavType
import androidx.navigation.compose.NavHost
import androidx.navigation.compose.composable
import androidx.navigation.navArgument
import com.wisp.messenger.api.WispApiClient
import com.wisp.messenger.api.models.AuthResponse
import com.wisp.messenger.ui.screens.chat.ChatScreen
import com.wisp.messenger.ui.screens.chats.ChatListScreen
import com.wisp.messenger.ui.screens.login.LoginScreen
import com.wisp.messenger.ui.screens.profile.ProfileScreen
import com.wisp.messenger.util.SessionManager

object Routes {
    const val LOGIN = "login"
    const val CHATS = "chats"
    const val CHAT = "chat/{chatId}?title={title}"
    const val PROFILE = "profile"

    fun chat(chatId: String, title: String = "Chat") =
        "chat/$chatId?title=${java.net.URLEncoder.encode(title, "UTF-8")}"
}

@Composable
fun WispNavHost(
    navController: NavHostController,
    apiClient: WispApiClient,
    sessionManager: SessionManager,
    onLoginSuccess: (baseUrl: String, auth: AuthResponse) -> Unit,
    onLogout: () -> Unit,
    modifier: Modifier = Modifier
) {
    val session by sessionManager.sessionFlow.collectAsState(initial = null)
    val startDestination = if (session?.isLoggedIn == true) Routes.CHATS else Routes.LOGIN

    NavHost(
        navController = navController,
        startDestination = startDestination,
        modifier = modifier
    ) {
        composable(Routes.LOGIN) {
            LoginScreen(
                apiClient = apiClient,
                initialBaseUrl = session?.baseUrl ?: "",
                onLoginSuccess = onLoginSuccess
            )
        }

        composable(Routes.CHATS) {
            ChatListScreen(
                apiClient = apiClient,
                onChatClick = { chatId ->
                    navController.navigate(Routes.chat(chatId))
                },
                onProfileClick = {
                    navController.navigate(Routes.PROFILE)
                }
            )
        }

        composable(
            route = Routes.CHAT,
            arguments = listOf(
                navArgument("chatId") { type = NavType.StringType },
                navArgument("title") {
                    type = NavType.StringType
                    nullable = true
                    defaultValue = "Chat"
                }
            )
        ) { backStackEntry ->
            val chatId = backStackEntry.arguments?.getString("chatId") ?: ""
            val title = backStackEntry.arguments?.getString("title") ?: "Chat"
            ChatScreen(
                apiClient = apiClient,
                chatId = chatId,
                chatTitle = title,
                onBack = { navController.popBackStack() }
            )
        }

        composable(Routes.PROFILE) {
            ProfileScreen(
                apiClient = apiClient,
                onBack = { navController.popBackStack() },
                onLogout = onLogout
            )
        }
    }
}
