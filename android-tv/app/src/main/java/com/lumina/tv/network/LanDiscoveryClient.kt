package com.lumina.tv.network

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress

@Serializable
data class DiscoveredServer(
    val serverId: String,
    val name: String,
    val address: String,
    val port: Int,
    val version: String = "1.0.0"
)

object LanDiscoveryClient {
    private const val DISCOVERY_PORT = 7359
    private val json = Json { ignoreUnknownKeys = true }

    /**
     * Broadcasts a UDP discovery probe on the local network and collects responses
     * from any Lumina Media Server instances listening on port 7359.
     */
    suspend fun discover(timeoutMs: Int = 2500): List<DiscoveredServer> = withContext(Dispatchers.IO) {
        val found = linkedMapOf<String, DiscoveredServer>()
        DatagramSocket().use { socket ->
            socket.broadcast = true
            socket.soTimeout = timeoutMs

            val probe = "Who is LuminaServer?".toByteArray(Charsets.UTF_8)
            val sendPacket = DatagramPacket(
                probe, probe.size,
                InetAddress.getByName("255.255.255.255"),
                DISCOVERY_PORT
            )
            socket.send(sendPacket)

            val deadline = System.currentTimeMillis() + timeoutMs
            val buf = ByteArray(2048)
            while (System.currentTimeMillis() < deadline) {
                try {
                    val recv = DatagramPacket(buf, buf.size)
                    socket.receive(recv)
                    val payload = String(recv.data, 0, recv.length, Charsets.UTF_8)
                    val server = json.decodeFromString<DiscoveredServer>(payload)
                    found[server.serverId] = server
                } catch (_: Exception) {
                    break
                }
            }
        }
        found.values.toList()
    }
}
