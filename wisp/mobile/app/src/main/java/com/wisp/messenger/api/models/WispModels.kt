package com.wisp.messenger.api.models

import com.google.gson.annotations.SerializedName

// ---- Auth ----

data class TokenLoginRequest(
    @SerializedName("token") val token: String
)

data class RefreshRequest(
    @SerializedName("refreshToken") val refreshToken: String
)

data class LogoutRequest(
    @SerializedName("refreshToken") val refreshToken: String
)

data class UserDto(
    @SerializedName("id") val id: String,
    @SerializedName("username") val username: String,
    @SerializedName("nickname") val nickname: String,
    @SerializedName("bio") val bio: String? = null,
    @SerializedName("avatarUrl") val avatarUrl: String? = null,
    @SerializedName("avatarDisplayUrl") val avatarDisplayUrl: String? = null,
    @SerializedName("createdAt") val createdAt: String? = null,
    @SerializedName("updatedAt") val updatedAt: String? = null,
    @SerializedName("online") val online: Boolean = false,
    @SerializedName("lastSeenAt") val lastSeenAt: String? = null,
    @SerializedName("status") val status: String? = null
)

data class AuthResponse(
    @SerializedName("user") val user: UserDto,
    @SerializedName("tokenType") val tokenType: String,
    @SerializedName("accessToken") val accessToken: String,
    @SerializedName("refreshToken") val refreshToken: String,
    @SerializedName("expiresIn") val expiresIn: Long,
    @SerializedName("expiresAt") val expiresAt: String
)

data class MeResponse(
    @SerializedName("user") val user: UserDto
)

// ---- OAuth (GitHub / Telegram) ----

data class GithubStartResponse(
    @SerializedName("authorizeUrl") val authorizeUrl: String,
    @SerializedName("state") val state: String,
    @SerializedName("expiresAt") val expiresAt: String
)

data class GithubPollResponse(
    @SerializedName("status") val status: String,
    @SerializedName("auth") val auth: AuthResponse? = null
)

data class TelegramStartResponse(
    @SerializedName("link") val link: String,
    @SerializedName("state") val state: String,
    @SerializedName("expiresAt") val expiresAt: String
)

data class TelegramPollResponse(
    @SerializedName("status") val status: String,
    @SerializedName("auth") val auth: AuthResponse? = null
)

// ---- Chats ----

data class ChatDto(
    @SerializedName("id") val id: String,
    @SerializedName("kind") val kind: String, // direct | favorites | secret
    @SerializedName("title") val title: String?,
    @SerializedName("username") val username: String?,
    @SerializedName("avatarUrl") val avatarUrl: String?,
    @SerializedName("avatarDisplayUrl") val avatarDisplayUrl: String?,
    @SerializedName("peerUserId") val peerUserId: String?,
    @SerializedName("lastMessageText") val lastMessageText: String?,
    @SerializedName("lastMessageAt") val lastMessageAt: String?,
    @SerializedName("peerOnline") val peerOnline: Boolean = false,
    @SerializedName("peerStatus") val peerStatus: String?,
    @SerializedName("peerTyping") val peerTyping: Boolean = false,
    @SerializedName("unreadCount") val unreadCount: Int = 0,
    @SerializedName("pinned") val pinned: Boolean = false,
    @SerializedName("muted") val muted: Boolean = false
)

data class ChatListResponse(
    @SerializedName("items") val items: List<ChatDto>,
    @SerializedName("nextCursor") val nextCursor: String? = null
)

data class CreateChatRequest(
    @SerializedName("username") val username: String,
    @SerializedName("secret") val secret: Boolean = false
)

// ---- Messages ----

data class MessageSender(
    @SerializedName("id") val id: String,
    @SerializedName("username") val username: String,
    @SerializedName("nickname") val nickname: String,
    @SerializedName("avatarUrl") val avatarUrl: String?
)

data class MessageDto(
    @SerializedName("id") val id: String,
    @SerializedName("chatId") val chatId: String,
    @SerializedName("sender") val sender: MessageSender,
    @SerializedName("text") val text: String,
    @SerializedName("algorithm") val algorithm: String? = null,
    @SerializedName("kind") val kind: String = "text",
    @SerializedName("createdAt") val createdAt: String,
    @SerializedName("status") val status: String? = null,
    @SerializedName("editedAt") val editedAt: String? = null
)

data class MessageListResponse(
    @SerializedName("items") val items: List<MessageDto>,
    @SerializedName("nextCursor") val nextCursor: String? = null
)

data class SendMessageRequest(
    @SerializedName("text") val text: String,
    @SerializedName("replyToId") val replyToId: String? = null,
    @SerializedName("algorithm") val algorithm: String? = null,
    @SerializedName("kind") val kind: String? = null
)

// ---- Errors ----

data class ErrorEnvelope(
    @SerializedName("error") val error: ErrorBody
)

data class ErrorBody(
    @SerializedName("code") val code: String,
    @SerializedName("message") val message: String,
    @SerializedName("requestId") val requestId: String?
)
