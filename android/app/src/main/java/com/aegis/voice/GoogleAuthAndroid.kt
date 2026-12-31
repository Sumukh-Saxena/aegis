package com.aegis.voice

import android.app.Activity
import android.content.Context
import android.content.Intent
import android.content.IntentSender
import com.google.android.gms.auth.api.identity.AuthorizationRequest
import com.google.android.gms.auth.api.identity.Identity
import com.google.android.gms.common.api.Scope

/**
 * Official Google Identity Services AuthorizationClient wrapper for Android.
 * Uses Google Play services instead of deprecated loopback URIs or unsupported custom URI schemes
 * for Android OAuth clients. Requests only read-only Calendar access (calendar.readonly).
 */
object GoogleAuthAndroid {
    private val CALENDAR_SCOPES = listOf(Scope(GoogleCalendarClient.SCOPE))

    private fun buildRequest(): AuthorizationRequest =
        AuthorizationRequest.builder()
            .setRequestedScopes(CALENDAR_SCOPES)
            .build()

    /**
     * Interactive authorization entry point. If consent UI is required, launches Google's
     * PendingIntent via [Activity.startIntentSenderForResult] using [requestCode].
     * Otherwise invokes [onToken] immediately with the granted access token.
     */
    fun authorizeInteractive(
        activity: Activity,
        requestCode: Int,
        onToken: (String) -> Unit,
        onError: (String) -> Unit,
    ) {
        try {
            Identity.getAuthorizationClient(activity)
                .authorize(buildRequest())
                .addOnSuccessListener { result ->
                    if (result.hasResolution()) {
                        val pending = result.pendingIntent
                        if (pending == null) {
                            onError("Google authorization required resolution but returned no prompt.")
                            return@addOnSuccessListener
                        }
                        try {
                            activity.startIntentSenderForResult(
                                pending.intentSender,
                                requestCode,
                                null,
                                0,
                                0,
                                0,
                            )
                        } catch (e: IntentSender.SendIntentException) {
                            onError("Could not launch Google authorization prompt: ${e.message}")
                        }
                    } else {
                        val token = result.accessToken
                        if (token.isNullOrBlank()) {
                            onError("Google authorization succeeded without returning an access token.")
                        } else {
                            onToken(token)
                        }
                    }
                }
                .addOnFailureListener { e ->
                    onError("Google authorization failed: ${e.message ?: e.javaClass.simpleName}")
                }
        } catch (e: Exception) {
            onError("Google Play services authorization unavailable: ${e.message ?: e.javaClass.simpleName}")
        }
    }

    /**
     * Non-interactive token lookup for background calendar synchronization.
     * Never shows UI; calls [onAuthRequired] if the user revoked access or must re-consent.
     */
    fun tryGetAccessTokenSilent(
        context: Context,
        onToken: (String) -> Unit,
        onAuthRequired: (String) -> Unit,
        onError: (String) -> Unit,
    ) {
        try {
            Identity.getAuthorizationClient(context.applicationContext)
                .authorize(buildRequest())
                .addOnSuccessListener { result ->
                    if (result.hasResolution()) {
                        onAuthRequired("Google Calendar authorization expired or was revoked. Open Calendar and tap Reconnect Google.")
                    } else {
                        val token = result.accessToken
                        if (token.isNullOrBlank()) {
                            onAuthRequired("Google did not return an access token. Reconnect Google Calendar.")
                        } else {
                            onToken(token)
                        }
                    }
                }
                .addOnFailureListener { e ->
                    onError("Google background auth failed: ${e.message ?: e.javaClass.simpleName}")
                }
        } catch (e: Exception) {
            onError("Google Play services unavailable: ${e.message ?: e.javaClass.simpleName}")
        }
    }

    /** Extracts the OAuth access token from an [Activity.onActivityResult] intent. */
    fun extractAccessTokenFromIntent(context: Context, data: Intent?): String? {
        if (data == null) return null
        val result = Identity.getAuthorizationClient(context).getAuthorizationResultFromIntent(data)
        return result.accessToken?.takeIf { it.isNotBlank() }
    }
}
