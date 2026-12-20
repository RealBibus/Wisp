package com.wisp.messenger.api

import com.google.gson.GsonBuilder
import com.wisp.messenger.api.models.*
import okhttp3.OkHttpClient
import okhttp3.logging.HttpLoggingInterceptor
import retrofit2.Retrofit
import retrofit2.converter.gson.GsonConverterFactory
import java.util.concurrent.TimeUnit

/**
 * Base API client for the Wisp mobile app.
 *
 * Structure mirrors the desktop client (Wisp.Messenger/Services/ApiClient.cs):
 *   - base URL configurable at runtime (login screen / settings)
 *   - Bearer token attached automatically after login
 *   - token refresh handled transparently
 *   - Gson for JSON (matches server contract in docs/API.md)
 *
 * Extend [WispApiService] with new endpoints as the messenger grows.
 */
class WispApiClient private constructor(
    private var okHttp: OkHttpClient
) {

    var baseUrl: String = DEFAULT_BASE_URL
        private set

    var accessToken: String? = null
        private set
    var refreshToken: String? = null
        private set

    @Volatile
    private var service: WispApiService = createService(baseUrl, okHttp)

    // ---- Auth ----

    suspend fun loginWithToken(serverToken: String): AuthResponse {
        val response = service.loginWithToken(TokenLoginRequest(serverToken))
        accessToken = response.accessToken
        refreshToken = response.refreshToken
        return response
    }

    suspend fun refreshSession(): AuthResponse? {
        val rt = refreshToken ?: return null
        return try {
            val response = service.refresh(RefreshRequest(rt))
            accessToken = response.accessToken
            refreshToken = response.refreshToken
            response
        } catch (e: Exception) {
            clearSession()
            null
        }
    }

    suspend fun logout() {
        val rt = refreshToken
        if (rt != null) {
            try { service.logout(LogoutRequest(rt)) } catch (_: Exception) { }
        }
        clearSession()
    }

    fun clearSession() {
        accessToken = null
        refreshToken = null
    }

    /** Save tokens from any auth flow (token login, GitHub, Telegram). */
    fun saveAuthResponse(auth: AuthResponse) {
        accessToken = auth.accessToken
        refreshToken = auth.refreshToken
    }

    fun setBaseUrl(url: String) {
        val newUrl = url.trimEnd('/')
        if (newUrl == baseUrl) return
        baseUrl = newUrl
        service = createService(baseUrl, okHttp)
    }

    // ---- Delegating calls ----

    suspend fun getMe() = service.getMe()
    suspend fun getChats(limit: Int = 30) = service.getChats(limit)
    suspend fun createChat(username: String, secret: Boolean = false) =
        service.createChat(CreateChatRequest(username, secret))
    suspend fun getMessages(chatId: String, limit: Int = 50) =
        service.getMessages(chatId, limit)
    suspend fun sendMessage(chatId: String, text: String) =
        service.sendMessage(chatId, SendMessageRequest(text))
    suspend fun markRead(chatId: String) = service.markRead(chatId)
    suspend fun heartbeat() = service.heartbeat()
    suspend fun health() = service.health()

    // ---- OAuth ----

    suspend fun githubStart() = service.githubStart()
    suspend fun githubPoll(state: String) = service.githubPoll(state)
    suspend fun telegramStart() = service.telegramStart()
    suspend fun telegramPoll(state: String) = service.telegramPoll(state)

    companion object {
        const val DEFAULT_BASE_URL = "http://10.0.2.2:8080"

        fun create(baseUrl: String = DEFAULT_BASE_URL): WispApiClient {
            val logging = HttpLoggingInterceptor().apply {
                level = HttpLoggingInterceptor.Level.BASIC
            }

            val authInterceptor = okhttp3.Interceptor { chain ->
                val original = chain.request()
                val requestBuilder = original.newBuilder()
                WispApiHolder.accessToken?.let { token ->
                    requestBuilder.header("Authorization", "Bearer $token")
                }
                chain.proceed(requestBuilder.build())
            }

            val okHttp = OkHttpClient.Builder()
                .addInterceptor(logging)
                .addInterceptor(authInterceptor)
                .connectTimeout(30, TimeUnit.SECONDS)
                .readTimeout(30, TimeUnit.SECONDS)
                .writeTimeout(30, TimeUnit.SECONDS)
                .build()

            val client = WispApiClient(okHttp)
            client.baseUrl = baseUrl.trimEnd('/')
            client.service = createService(client.baseUrl, okHttp)
            WispApiHolder.instance = client
            return client
        }

        private fun createService(baseUrl: String, okHttp: OkHttpClient): WispApiService {
            val gson = GsonBuilder().setLenient().create()
            val retrofit = Retrofit.Builder()
                .baseUrl(ensureTrailingSlash(baseUrl))
                .client(okHttp)
                .addConverterFactory(GsonConverterFactory.create(gson))
                .build()
            return retrofit.create(WispApiService::class.java)
        }

        private fun ensureTrailingSlash(url: String): String =
            if (url.endsWith("/")) url else "$url/"
    }
}

/**
 * Simple holder so the auth interceptor can access the current token
 * without a circular dependency between client and interceptor.
 */
object WispApiHolder {
    @Volatile
    var instance: WispApiClient? = null

    val accessToken: String?
        get() = instance?.accessToken
}
