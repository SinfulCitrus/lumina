package com.lumina.tv.ui

import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.media3.common.MediaItem
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.ui.PlayerView
import androidx.tv.material3.Button as TvButton
import androidx.tv.material3.Card as TvCard
import androidx.tv.material3.ExperimentalTvMaterial3Api
import androidx.tv.material3.Text as TvText
import coil.compose.AsyncImage
import com.lumina.tv.network.*
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

class MainActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContent {
            LuminaTvApp()
        }
    }
}

@OptIn(ExperimentalTvMaterial3Api::class)
@Composable
fun LuminaTvApp() {
    val scope = rememberCoroutineScope()
    var serverUrl by remember { mutableStateOf("") }
    var token by remember { mutableStateOf<String?>(null) }
    var discovered by remember { mutableStateOf<List<DiscoveredServer>>(emptyList()) }
    var homeFeed by remember { mutableStateOf<HomeFeedDto?>(null) }
    var selectedItem by remember { mutableStateOf<MediaItemDetailDto?>(null) }
    var playingVersionId by remember { mutableStateOf<String?>(null) }
    var username by remember { mutableStateOf("admin") }
    var password by remember { mutableStateOf("") }
    var errorMsg by remember { mutableStateOf<String?>(null) }

    val api = remember(serverUrl, token) {
        if (serverUrl.isNotBlank()) LuminaApiFactory.create(serverUrl) { token } else null
    }

    LaunchedEffect(Unit) {
        discovered = LanDiscoveryClient.discover()
        if (discovered.isNotEmpty() && serverUrl.isBlank()) {
            serverUrl = discovered.first().address
        }
    }

    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(Color(0xFF0B0D12))
    ) {
        when {
            // 1. Full-screen Media3 ExoPlayer (supports Direct Play + Upscaled versions + Resume sync)
            playingVersionId != null && selectedItem != null && token != null -> {
                val streamUrl = LuminaApiFactory.directStreamUrl(serverUrl, playingVersionId!!, token!!)
                ExoPlayerScreen(
                    streamUrl = streamUrl,
                    onProgress = { pos, dur ->
                        scope.launch {
                            runCatching {
                                api?.updateProgress(
                                    selectedItem!!.id,
                                    UpdateProgressRequest(pos, dur, playingVersionId)
                                )
                            }
                        }
                    },
                    onBack = { playingVersionId = null }
                )
            }

            // 2. Detail screen with Original vs Upscaled version picker
            selectedItem != null -> {
                val detail = selectedItem!!
                Column(modifier = Modifier.fillMaxSize().padding(48.dp)) {
                    TvButton(onClick = { selectedItem = null }) { TvText("← Back") }
                    Spacer(Modifier.height(20.dp))
                    TvText(detail.title, style = MaterialTheme.typography.headlineLarge, color = Color.White)
                    detail.overview?.let {
                        Spacer(Modifier.height(8.dp))
                        TvText(it, color = Color(0xFFB8C0D4), maxLines = 3)
                    }
                    Spacer(Modifier.height(24.dp))
                    TvText("Select Version to Play:", color = Color(0xFF818CF8))
                    Spacer(Modifier.height(12.dp))
                    LazyRow(horizontalArrangement = Arrangement.spacedBy(16.dp)) {
                        items(detail.versions) { ver ->
                            TvButton(onClick = { playingVersionId = ver.id }) {
                                TvText("${ver.label} (${ver.width}×${ver.height})")
                            }
                        }
                    }
                }
            }

            // 3. Home D-pad Browser
            token != null && homeFeed != null -> {
                LazyColumn(
                    modifier = Modifier.fillMaxSize().padding(36.dp),
                    verticalArrangement = Arrangement.spacedBy(28.dp)
                ) {
                    item {
                        TvText("Lumina TV", style = MaterialTheme.typography.headlineMedium, color = Color.White)
                    }
                    if (homeFeed!!.continueWatching.isNotEmpty()) {
                        item {
                            MediaRow("Continue Watching", homeFeed!!.continueWatching, serverUrl) { id ->
                                scope.launch { selectedItem = api?.getItemDetail(id) }
                            }
                        }
                    }
                    item {
                        MediaRow("Recently Added Movies", homeFeed!!.recentlyAddedMovies, serverUrl) { id ->
                            scope.launch { selectedItem = api?.getItemDetail(id) }
                        }
                    }
                }
            }

            // 4. Connect & Sign In Screen
            else -> {
                Column(
                    modifier = Modifier.align(Alignment.Center).width(480.dp).padding(32.dp),
                    verticalArrangement = Arrangement.spacedBy(14.dp)
                ) {
                    TvText("Connect to Lumina Server", style = MaterialTheme.typography.headlineMedium, color = Color.White)

                    if (discovered.isNotEmpty()) {
                        TvText("Discovered on Local Network:", color = Color(0xFF34D399))
                        discovered.forEach { srv ->
                            TvButton(onClick = { serverUrl = srv.address }) {
                                TvText("${srv.name} (${srv.address})")
                            }
                        }
                    }

                    OutlinedTextField(value = serverUrl, onValueChange = { serverUrl = it }, label = { Text("Server URL (http://192.168.x.x:8096)") })
                    OutlinedTextField(value = username, onValueChange = { username = it }, label = { Text("Username") })
                    OutlinedTextField(value = password, onValueChange = { password = it }, label = { Text("Password") })

                    errorMsg?.let { TvText(it, color = Color(0xFFF87171)) }

                    TvButton(onClick = {
                        scope.launch {
                            errorMsg = null
                            runCatching {
                                val client = LuminaApiFactory.create(serverUrl) { null }
                                val auth = client.login(LoginRequest(username, password))
                                token = auth.token
                                val authed = LuminaApiFactory.create(serverUrl) { auth.token }
                                homeFeed = authed.getHome()
                            }.onFailure { errorMsg = it.message ?: "Connection failed" }
                        }
                    }) {
                        TvText("Sign In")
                    }
                }
            }
        }
    }
}

@OptIn(ExperimentalTvMaterial3Api::class)
@Composable
private fun MediaRow(
    title: String,
    items: List<MediaItemSummaryDto>,
    serverUrl: String,
    onSelect: (String) -> Unit
) {
    Column {
        TvText(title, style = MaterialTheme.typography.titleLarge, color = Color.White)
        Spacer(Modifier.height(12.dp))
        LazyRow(horizontalArrangement = Arrangement.spacedBy(16.dp)) {
            items(items) { item ->
                TvCard(
                    onClick = { onSelect(item.id) },
                    modifier = Modifier.width(160.dp).height(250.dp)
                ) {
                    Column(Modifier.fillMaxSize().background(Color(0xFF1B2030))) {
                        AsyncImage(
                            model = item.posterUrl?.let { "${serverUrl.trimEnd('/')}$it" },
                            contentDescription = item.title,
                            modifier = Modifier.fillMaxWidth().height(195.dp)
                        )
                        TvText(
                            text = if (item.hasUpscaledVersion) "✦ ${item.title}" else item.title,
                            color = Color.White,
                            maxLines = 1,
                            modifier = Modifier.padding(8.dp)
                        )
                    }
                }
            }
        }
    }
}

@OptIn(ExperimentalTvMaterial3Api::class)
@Composable
private fun ExoPlayerScreen(
    streamUrl: String,
    onProgress: (Double, Double) -> Unit,
    onBack: () -> Unit
) {
    val context = LocalContext.current
    val player = remember(streamUrl) {
        ExoPlayer.Builder(context).build().apply {
            setMediaItem(MediaItem.fromUri(streamUrl))
            prepare()
            playWhenReady = true
        }
    }

    LaunchedEffect(player) {
        while (true) {
            delay(10_000)
            if (player.duration > 0) {
                onProgress(player.currentPosition / 1000.0, player.duration / 1000.0)
            }
        }
    }

    DisposableEffect(Unit) {
        onDispose { player.release() }
    }

    Box(Modifier.fillMaxSize()) {
        AndroidView(
            factory = { PlayerView(it).apply { this.player = player } },
            modifier = Modifier.fillMaxSize()
        )
        TvButton(
            onClick = onBack,
            modifier = Modifier.align(Alignment.TopStart).padding(24.dp)
        ) {
            TvText("← Back")
        }
    }
}
