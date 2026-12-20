package com.wisp.web.dto;

import com.fasterxml.jackson.annotation.JsonIgnore;
import com.fasterxml.jackson.annotation.JsonProperty;
import com.fasterxml.jackson.annotation.JsonSetter;

import java.time.Instant;
import java.time.LocalDate;
import java.util.List;
import java.util.Map;

public final class ApiDtos {

    private ApiDtos() {
    }

    public record ServerTokenLoginRequest(String token) {
    }

    public record RefreshRequest(String refreshToken) {
    }

    public record TelegramWidgetLoginRequest(
            long id,
            @JsonProperty("first_name") String firstName,
            @JsonProperty("last_name") String lastName,
            @JsonProperty("username") String username,
            @JsonProperty("photo_url") String photoUrl,
            @JsonProperty("auth_date") long authDate,
            String hash
    ) {
    }

    public static final class UpdateProfileRequest extends UpdateProfileSettingsRequest {
        private String nickname;
        private String username;
        private String bio;

        public UpdateProfileRequest() {
        }

        public UpdateProfileRequest(String nickname, String username, String bio) {
            this.nickname = nickname;
            this.username = username;
            this.bio = bio;
        }

        @JsonSetter("nickname")
        public void setNickname(String nickname) {
            this.nickname = nickname;
        }

        @JsonSetter("username")
        public void setUsername(String username) {
            this.username = username;
        }

        @JsonSetter("bio")
        public void setBio(String bio) {
            this.bio = bio;
        }

        @JsonIgnore
        public String nickname() {
            return nickname;
        }

        @JsonIgnore
        public String username() {
            return username;
        }

        @JsonIgnore
        public String bio() {
            return bio;
        }
    }

    public static class UpdateProfileSettingsRequest {
        private LocalDate birthDate;
        private Boolean showBirthDate;
        private boolean birthDateSet;
        private boolean showBirthDateSet;

        @JsonSetter("birthDate")
        public void setBirthDate(LocalDate birthDate) {
            this.birthDate = birthDate;
            this.birthDateSet = true;
        }

        @JsonSetter("showBirthDate")
        public void setShowBirthDate(Boolean showBirthDate) {
            this.showBirthDate = showBirthDate;
            this.showBirthDateSet = true;
        }

        @JsonIgnore
        public LocalDate birthDate() {
            return birthDate;
        }

        @JsonIgnore
        public Boolean showBirthDate() {
            return showBirthDate;
        }

        @JsonIgnore
        public boolean birthDateSet() {
            return birthDateSet;
        }

        @JsonIgnore
        public boolean showBirthDateSet() {
            return showBirthDateSet;
        }
    }

    public record UserEnvelope(UserDto user) {
    }

    public record AuthResponse(
            UserDto user,
            String tokenType,
            String accessToken,
            String refreshToken,
            long expiresIn,
            Instant expiresAt
    ) {
    }

    public record UsernameAvailabilityResponse(String username, boolean available, String reason) {
    }

    public record UserSearchResponse(List<UserDto> users) {
    }

    public record SessionListResponse(List<SessionDto> items) {
    }

    public record CreateBotRequest(String name, String description, String greeting, String capabilities) {
    }

    public record UpdateBotRequest(String name, String description, String greeting, String capabilities) {
    }

    public record BotCreatedResponse(BotDto bot, String apiKey) {
    }

    public record BotListResponse(List<BotDto> items) {
    }

    public record BotButtonDto(String text, String callbackData, String url, String style) {
    }

    public record BotSendRequest(String userId, String text, List<BotButtonDto> buttons) {
    }

    public record BotMessagePayload(String text, List<BotButtonDto> buttons) {
    }

    public record BotCallbackRequest(String messageId, String callbackData) {
    }

    /** Stored payload of a "bot_callback" message: the pressed button's label is kept
     *  so clients can render a human-readable text instead of raw callback data. */
    public record BotCallbackPayload(String messageId, String callbackData, String label) {
    }

    public record GithubStartResponse(String authorizeUrl, String state, Instant expiresAt) {
    }

    public record GithubPollResponse(String status, AuthResponse auth) {
    }

    public record TelegramStartResponse(String link, String state, Instant expiresAt) {
    }

    public record TelegramPollResponse(String status, AuthResponse auth) {
    }

    public record CreateServerTokenRequest(String label) {
    }

    public record AdminTokenDto(
            String id,
            String prefix,
            String label,
            String userId,
            Instant createdAt,
            Instant activatedAt,
            Instant lastUsedAt,
            Instant revokedAt
    ) {
    }

    public record AdminTokenIssued(AdminTokenDto token, String value) {
    }

    public record AdminTokenListResponse(List<AdminTokenDto> items) {
    }

    public record ChatDto(
            String id,
            String kind,
            String title,
            String username,
            String avatarUrl,
            Instant createdAt,
            String peerUserId,
            String lastMessageText,
            Instant lastMessageAt,
            boolean peerOnline,
            Instant peerLastSeenAt,
            String peerStatus,
            boolean peerTyping,
            int unreadCount,
            String avatarDisplayUrl,
            boolean pinned,
            boolean muted,
            Instant mutedUntil,
            String peerBio,
            boolean isBot,
            boolean systemBot
    ) {
    }

    public record ChatListResponse(List<ChatDto> items, String nextCursor) {
    }

    public record CreateChatRequest(String username, Boolean secret) {
    }

    public record SendMessageRequest(String text, String replyToId, String algorithm, String kind,
                                     String forwardedFrom, String forwardedPreview) {
    }

    public record EditMessageRequest(String text) {
    }

    public record ForwardMessageRequest(String fromChatId, String messageId) {
    }

    public record DeleteMessageRequest(boolean forEveryone) {
    }


    public record PinRequest(String scope) {
    }

    public record LimitsDto(int maxTextLength, int maxVoiceSeconds, int maxCallMinutes, long maxFileBytes) {
    }


    public record UpdateLimitsRequest(Integer maxTextLength, Integer maxVoiceSeconds,
                                      Integer maxCallMinutes, Long maxFileBytes) {
    }

    public record AdminLogsResponse(List<String> lines) {
    }

    public record ServiceToggleDto(String service, boolean enabled) {
    }

    public record ServiceToggleListResponse(List<ServiceToggleDto> items) {
    }

    public record UpdateServiceToggleRequest(Boolean enabled) {
    }

    public record AdminUserDto(String id, String username, String nickname, boolean isAdmin) {
    }

    public record UpdateAdminRoleRequest(Boolean admin) {
    }

    public record ClientConfigDto(boolean allowDeleteOthersMessages, LimitsDto limits,
                                  Map<String, Boolean> serviceToggles) {
    }


    public record LinkPreviewDto(String url, String host, String title, String thumbnail) {
    }

    public record PollOptionDto(String id, String text, int votes, List<String> voters) {
    }

    public record PollDto(
            String id,
            String question,
            List<PollOptionDto> options,
            int totalVotes,
            boolean closed,
            boolean votedOptionIdSet,
            String myVoteOptionId
    ) {
    }

    public record CreatePollRequest(String question, List<String> options) {
    }

    public record VotePollRequest(String optionId) {
    }

    public record MessageSenderDto(String id, String username, String nickname, String avatarUrl,
                                   String avatarDisplayUrl) {
    }

    public record ReplyPreviewDto(String id, String text, String senderNickname) {
    }

    public record MessageDto(
            String id,
            String chatId,
            MessageSenderDto sender,
            String text,
            String algorithm,
            String kind,
            Instant createdAt,
            ReplyPreviewDto replyTo,
            String status,
            String pinScope,
            Instant editedAt,
            String forwardedFromSenderNickname,
            String forwardedFromText,
            List<BotButtonDto> buttons,
            String callbackData
    ) {
    }

    public record MessageListResponse(List<MessageDto> items, String nextCursor) {
    }
}
