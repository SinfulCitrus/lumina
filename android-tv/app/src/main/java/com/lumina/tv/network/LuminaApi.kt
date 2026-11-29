package com.lumina.tv.network

import com.jakewharton.retrofit2.converter.kotlinx.serialization.asConverterFactory
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import retrofit2.Retrofit
import retrofit2.http.Body
import retrofit2.http.GET
import retrofit2.http.POST
import retrofit2.http.Path

@Serializable data class LoginRequest(val username: String, val password: String)
@Serializable data class UserDto(val id: String, val username: String, val displayName: String, val isAdmin: Boolean)
@Serializable data class AuthResponse(val token: String, val user: UserDto)

@Serializable
data class MediaVersionDto(
    val id: String,
    val label: String,
    val isOriginal: Boolean,
    val width: Int,
    val height: Int,
    val videoCodec: String
)

@Serializable
data class MediaItemSummaryDto(
    val id: String,
    val title: String,
    val seriesTitle: String? = null,
    val seasonNumber: Int? = null,
    val episodeNumber: Int? = null,
    val year: Int? = null,
    val posterUrl: String? = null,
    val hasUpscaledVersion: Boolean = false,
    val maxHeight: Int = 0
)

@Serializable
data class MediaItemDetailDto(
    val id: String,
    val title: String,
    val overview: String? = null,
    val year: Int? = null,
    val posterUrl: String? = null,
    val backdropUrl: String? = null,
    val versions: List<MediaVersionDto> = emptyList()
)

@Serializable
data class HomeFeedDto(
    val continueWatching: List<MediaItemSummaryDto> = emptyList(),
    val nextUp: List<MediaItemSummaryDto> = emptyList(),
    val recentlyAddedMovies: List<MediaItemSummaryDto> = emptyList()
)

@Serializable
data class UpdateProgressRequest(
    val positionSeconds: Double,
    val durationSeconds: Double,
    val preferredVersionId: String? = null
)

interface LuminaApi {
    @POST("api/v1/auth/login")
    suspend fun login(@Body req: LoginRequest): AuthResponse

    @GET("api/v1/media/home")
    suspend fun getHome(): HomeFeedDto

    @GET("api/v1/media/items/{id}")
    suspend fun getItemDetail(@Path("id") id: String): MediaItemDetailDto

    @POST("api/v1/media/items/{id}/progress")
    suspend fun updateProgress(@Path("id") id: String, @Body req: UpdateProgressRequest)
}

object LuminaApiFactory {
    private val json = Json { ignoreUnknownKeys = true }

    fun create(baseUrl: String, tokenProvider: () -> String?): LuminaApi {
        val normalized = if (baseUrl.endsWith("/")) baseUrl else "$baseUrl/"
        val client = OkHttpClient.Builder()
            .addInterceptor { chain ->
                val req = chain.request().newBuilder()
                tokenProvider()?.let { req.addHeader("Authorization", "Bearer $it") }
                chain.proceed(req.build())
            }
            .build()

        return Retrofit.Builder()
            .baseUrl(normalized)
            .client(client)
            .addConverterFactory(json.asConverterFactory("application/json".toMediaType()))
            .build()
            .create(LuminaApi::class.java)
    }

    fun directStreamUrl(baseUrl: String, versionId: String, token: String): String =
        "${baseUrl.trimEnd('/')}/api/v1/stream/$versionId/direct?token=$token"
}
