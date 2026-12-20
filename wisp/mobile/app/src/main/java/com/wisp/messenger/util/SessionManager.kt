package com.wisp.messenger.util

import android.content.Context
import androidx.datastore.preferences.core.*
import androidx.datastore.preferences.preferencesDataStore
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.map

private val Context.dataStore by preferencesDataStore(name = "wisp_session")

object SessionKeys {
    val BASE_URL = stringPreferencesKey("base_url")
    val ACCESS_TOKEN = stringPreferencesKey("access_token")
    val REFRESH_TOKEN = stringPreferencesKey("refresh_token")
    val USER_ID = stringPreferencesKey("user_id")
    val USERNAME = stringPreferencesKey("username")
    val NICKNAME = stringPreferencesKey("nickname")
    val IS_LOGGED_IN = booleanPreferencesKey("is_logged_in")
}

data class SessionState(
    val baseUrl: String = "",
    val accessToken: String? = null,
    val refreshToken: String? = null,
    val userId: String? = null,
    val username: String? = null,
    val nickname: String? = null,
    val isLoggedIn: Boolean = false
)

class SessionManager(private val context: Context) {

    val sessionFlow: Flow<SessionState> = context.dataStore.data.map { prefs ->
        SessionState(
            baseUrl = prefs[SessionKeys.BASE_URL] ?: "",
            accessToken = prefs[SessionKeys.ACCESS_TOKEN],
            refreshToken = prefs[SessionKeys.REFRESH_TOKEN],
            userId = prefs[SessionKeys.USER_ID],
            username = prefs[SessionKeys.USERNAME],
            nickname = prefs[SessionKeys.NICKNAME],
            isLoggedIn = prefs[SessionKeys.IS_LOGGED_IN] ?: false
        )
    }

    suspend fun saveBaseUrl(url: String) {
        context.dataStore.edit { prefs ->
            prefs[SessionKeys.BASE_URL] = url
        }
    }

    suspend fun saveSession(
        baseUrl: String,
        accessToken: String,
        refreshToken: String,
        userId: String,
        username: String,
        nickname: String
    ) {
        context.dataStore.edit { prefs ->
            prefs[SessionKeys.BASE_URL] = baseUrl
            prefs[SessionKeys.ACCESS_TOKEN] = accessToken
            prefs[SessionKeys.REFRESH_TOKEN] = refreshToken
            prefs[SessionKeys.USER_ID] = userId
            prefs[SessionKeys.USERNAME] = username
            prefs[SessionKeys.NICKNAME] = nickname
            prefs[SessionKeys.IS_LOGGED_IN] = true
        }
    }

    suspend fun clearSession() {
        context.dataStore.edit { prefs ->
            prefs.remove(SessionKeys.ACCESS_TOKEN)
            prefs.remove(SessionKeys.REFRESH_TOKEN)
            prefs.remove(SessionKeys.USER_ID)
            prefs.remove(SessionKeys.USERNAME)
            prefs.remove(SessionKeys.NICKNAME)
            prefs[SessionKeys.IS_LOGGED_IN] = false
        }
    }

    suspend fun getBaseUrl(): String? {
        var result: String? = null
        context.dataStore.edit { prefs ->
            result = prefs[SessionKeys.BASE_URL]
        }
        return result
    }
}
