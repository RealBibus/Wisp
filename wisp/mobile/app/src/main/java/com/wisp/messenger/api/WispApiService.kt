package com.wisp.messenger.api

import com.wisp.messenger.api.models.*
import retrofit2.Response
import retrofit2.http.*

interface WispApiService {

    // ---- Auth (public) ----

    @POST("api/v1/auth/token")
    suspend fun loginWithToken(@Body body: TokenLoginRequest): AuthResponse

    @POST("api/v1/auth/refresh")
    suspend fun refresh(@Body body: RefreshRequest): AuthResponse

    @POST("api/v1/auth/logout")
    suspend fun logout(@Body body: LogoutRequest): Response<Unit>

    // ---- GitHub OAuth (public) ----

    @GET("api/v1/auth/github/start")
    suspend fun githubStart(): GithubStartResponse

    @GET("api/v1/auth/github/poll")
    suspend fun githubPoll(@Query("state") state: String): GithubPollResponse

    // ---- Telegram login (public) ----

    @GET("api/v1/auth/telegram/start")
    suspend fun telegramStart(): TelegramStartResponse

    @GET("api/v1/auth/telegram/poll")
    suspend fun telegramPoll(@Query("state") state: String): TelegramPollResponse

    // ---- Users ----

    @GET("api/v1/users/me")
    suspend fun getMe(): MeResponse

    @PATCH("api/v1/users/me")
    suspend fun updateMe(@Body body: Map<String, String?>): MeResponse

    @GET("api/v1/users/search")
    suspend fun searchUsers(@Query("q") query: String): Map<String, List<UserDto>>

    // ---- Chats ----

    @GET("api/v1/chats")
    suspend fun getChats(@Query("limit") limit: Int = 30): ChatListResponse

    @POST("api/v1/chats")
    suspend fun createChat(@Body body: CreateChatRequest): ChatDto

    @GET("api/v1/chats/{chatId}/messages")
    suspend fun getMessages(
        @Path("chatId") chatId: String,
        @Query("limit") limit: Int = 50
    ): MessageListResponse

    @POST("api/v1/chats/{chatId}/messages")
    suspend fun sendMessage(
        @Path("chatId") chatId: String,
        @Body body: SendMessageRequest
    ): MessageDto

    @POST("api/v1/chats/{chatId}/read")
    suspend fun markRead(@Path("chatId") chatId: String): Response<Unit>

    // ---- Presence / config ----

    @POST("api/v1/presence/heartbeat")
    suspend fun heartbeat(): Response<Unit>

    @GET("api/v1/client-config")
    suspend fun getClientConfig(): Map<String, Any>

    @GET("healthz")
    suspend fun health(): Map<String, String>
}
