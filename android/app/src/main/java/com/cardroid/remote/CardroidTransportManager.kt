package com.cardroid.remote

import android.annotation.SuppressLint
import android.bluetooth.BluetoothAdapter
import android.bluetooth.BluetoothDevice
import android.bluetooth.BluetoothSocket
import android.content.Context
import android.content.SharedPreferences
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import org.json.JSONArray
import org.json.JSONObject
import java.io.BufferedReader
import java.io.BufferedWriter
import java.io.InputStreamReader
import java.io.OutputStreamWriter
import java.util.UUID
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean

/**
 * Dual-mode transport for Cardroid Remote:
 * 1. Primary (Car Mode): Native Bluetooth Classic RFCOMM (SPP) — 100% offline/no-WiFi link to CHUWI N5100.
 * 2. Dev/USB Mode: WebSocket over USB ('adb reverse tcp:48291 tcp:48291') for instant live testing.
 */
object CardroidTransportManager {
    val CARDROID_UUID: UUID = UUID.fromString("e7c4a1b0-5d9f-4c8e-9a21-6b8d7f3e2c10")
    private const val PREFS_NAME = "cardroid_prefs"
    private const val KEY_MODE = "transport_mode"
    private const val KEY_BT_ADDR = "bt_address"
    private const val KEY_WS_URL = "ws_url"

    private val sendExecutor = Executors.newSingleThreadExecutor()
    private val okHttp = OkHttpClient.Builder()
        .pingInterval(15, TimeUnit.SECONDS)
        .connectTimeout(5, TimeUnit.SECONDS)
        .readTimeout(0, TimeUnit.MILLISECONDS)
        .build()

    private var appContext: Context? = null
    private var prefs: SharedPreferences? = null
    private var initialized = false
    private var btSocket: BluetoothSocket? = null
    private var btWriter: BufferedWriter? = null
    private var btThread: Thread? = null
    private val btKeepAlive = AtomicBoolean(false)

    private var webSocket: WebSocket? = null
    private val wsKeepAlive = AtomicBoolean(false)

    @Volatile var connected: Boolean = false
        private set
    @Volatile var transportMode: String = "disconnected" // "bluetooth" | "usb" | "disconnected"
        private set
    @Volatile var peerName: String = ""
        private set
    @Volatile var detail: String = "Aguardando conexão..."
        private set

    var onMessage: ((String) -> Unit)? = null
    var onStatusChanged: ((String) -> Unit)? = null

    @Synchronized
    fun init(context: Context) {
        if (appContext == null) {
            appContext = context.applicationContext
        }
        if (prefs == null) {
            prefs = context.applicationContext.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
        }
        if (initialized) return
        initialized = true
        autoResumeLastConnection()
    }

    fun autoResumeLastConnection() {
        val p = prefs ?: return
        val lastMode = p.getString(KEY_MODE, "") ?: ""
        val lastAddr = p.getString(KEY_BT_ADDR, "") ?: ""
        val lastWs = p.getString(KEY_WS_URL, "ws://127.0.0.1:48291/ws") ?: "ws://127.0.0.1:48291/ws"

        when {
            lastMode == "bluetooth" && lastAddr.isNotEmpty() -> connectBluetooth(lastAddr)
            lastMode == "usb" -> connectUsbDev(lastWs)
            else -> {
                // First launch convenience: try USB dev bridge if active, otherwise stay ready for BT pick
                connectUsbDev(lastWs)
            }
        }
    }

    @SuppressLint("MissingPermission")
    fun getPairedBluetoothDevicesJson(): String {
        val arr = JSONArray()
        try {
            val adapter = BluetoothAdapter.getDefaultAdapter()
            val bonded = adapter?.bondedDevices ?: emptySet()
            val currentAddr = prefs?.getString(KEY_BT_ADDR, "") ?: ""
            for (dev in bonded) {
                val obj = JSONObject()
                obj.put("name", dev.name ?: dev.address)
                obj.put("address", dev.address)
                obj.put("connected", connected && transportMode == "bluetooth" && dev.address == currentAddr)
                arr.put(obj)
            }
        } catch (_: Exception) {
            // Permission or BT off
        }
        return arr.toString()
    }

    fun getStatusJson(kioskActive: Boolean = false): String {
        val obj = JSONObject()
        obj.put("connected", connected)
        obj.put("transport", if (connected) transportMode else "disconnected")
        obj.put("peerName", peerName)
        obj.put("detail", detail)
        obj.put("kioskActive", kioskActive)
        return obj.toString()
    }

    @SuppressLint("MissingPermission")
    fun connectBluetooth(address: String) {
        disconnect()
        prefs?.edit()?.putString(KEY_MODE, "bluetooth")?.putString(KEY_BT_ADDR, address)?.apply()
        btKeepAlive.set(true)

        btThread = Thread {
            var backoffMs = 1500L
            while (btKeepAlive.get()) {
                try {
                    val adapter = BluetoothAdapter.getDefaultAdapter()
                    if (adapter == null || !adapter.isEnabled) {
                        updateStatus(false, "disconnected", "", "Bluetooth desligado no celular")
                        Thread.sleep(3000)
                        continue
                    }

                    val device: BluetoothDevice = adapter.getRemoteDevice(address)
                    val devName = device.name ?: address
                    updateStatus(false, "disconnected", devName, "Conectando via Bluetooth...")

                    try { adapter.cancelDiscovery() } catch (_: Exception) {}

                    val socket = device.createRfcommSocketToServiceRecord(CARDROID_UUID)
                    socket.connect()

                    btSocket = socket
                    btWriter = BufferedWriter(OutputStreamWriter(socket.outputStream, Charsets.UTF_8))
                    backoffMs = 1500L
                    updateStatus(true, "bluetooth", devName, "Bluetooth conectado")

                    // Request fresh state + game library + send OTA version handshake immediately
                    appContext?.let { sendLine(OtaManager.buildHelloMessage(it)) }
                    sendLine("""{"type":"state.request","payload":{}}""")
                    sendLine("""{"type":"games.list","payload":{}}""")

                    val reader = BufferedReader(InputStreamReader(socket.inputStream, Charsets.UTF_8))
                    while (btKeepAlive.get()) {
                        val line = reader.readLine() ?: break
                        if (line.isNotBlank()) {
                            dispatchIncoming(line)
                        }
                    }
                } catch (_: Exception) {
                    // Will retry cleanly when car PC wakes up
                } finally {
                    closeBtSocket()
                    if (btKeepAlive.get()) {
                        updateStatus(false, "disconnected", peerName, "Reconectando Bluetooth...")
                        try { Thread.sleep(backoffMs) } catch (_: InterruptedException) { break }
                        backoffMs = minOf(5000L, backoffMs + 700L)
                    }
                }
            }
        }.apply {
            name = "CardroidBT"
            isDaemon = true
            start()
        }
    }

    fun connectUsbDev(url: String) {
        disconnect()
        prefs?.edit()?.putString(KEY_MODE, "usb")?.putString(KEY_WS_URL, url)?.apply()
        wsKeepAlive.set(true)
        openWebSocket(url)
    }

    @Synchronized
    private fun openWebSocket(url: String) {
        if (!wsKeepAlive.get()) return
        try { webSocket?.cancel() } catch (_: Exception) {}
        webSocket = null
        updateStatus(false, "disconnected", "Cardroid PC", "Conectando USB/WS...")

        val req = Request.Builder().url(url).build()
        webSocket = okHttp.newWebSocket(req, object : WebSocketListener() {
            override fun onOpen(ws: WebSocket, response: Response) {
                updateStatus(true, "usb", "Cardroid PC", "USB / Local conectado")
                appContext?.let { ws.send(OtaManager.buildHelloMessage(it)) }
                ws.send("""{"type":"state.request","payload":{}}""")
                ws.send("""{"type":"games.list","payload":{}}""")
            }

            override fun onMessage(ws: WebSocket, text: String) {
                text.split('\n').forEach { line ->
                    val trimmed = line.trim()
                    if (trimmed.isNotEmpty()) dispatchIncoming(trimmed)
                }
            }

            override fun onClosed(ws: WebSocket, code: Int, reason: String) {
                scheduleWsReconnect(url)
            }

            override fun onFailure(ws: WebSocket, t: Throwable, response: Response?) {
                scheduleWsReconnect(url)
            }
        })
    }

    private fun scheduleWsReconnect(url: String) {
        webSocket = null
        if (!wsKeepAlive.get()) return
        updateStatus(false, "disconnected", "", "Aguardando PC (USB / BT)...")
        sendExecutor.execute {
            try { Thread.sleep(2500) } catch (_: InterruptedException) {}
            if (wsKeepAlive.get()) openWebSocket(url)
        }
    }

    fun sendLine(json: String) {
        sendExecutor.execute {
            try {
                if (transportMode == "bluetooth") {
                    btWriter?.let { w ->
                        w.write(json)
                        w.newLine()
                        w.flush()
                    }
                } else if (transportMode == "usb") {
                    webSocket?.send(json)
                }
            } catch (_: Exception) {
                // Connection loop handles reconnect
            }
        }
    }

    fun disconnect() {
        btKeepAlive.set(false)
        wsKeepAlive.set(false)
        closeBtSocket()
        try { btThread?.interrupt() } catch (_: Exception) {}
        btThread = null
        try { webSocket?.close(1000, "switch") } catch (_: Exception) {}
        webSocket = null
        updateStatus(false, "disconnected", "", "Desconectado")
    }

    private fun closeBtSocket() {
        try { btWriter?.close() } catch (_: Exception) {}
        try { btSocket?.close() } catch (_: Exception) {}
        btWriter = null
        btSocket = null
    }

    private fun dispatchIncoming(line: String) {
        val ctx = appContext
        if (ctx != null && OtaManager.tryHandleMessage(ctx, line)) {
            return
        }
        onMessage?.invoke(line)
    }

    private fun updateStatus(isConn: Boolean, mode: String, peer: String, info: String) {
        connected = isConn
        transportMode = mode
        peerName = peer
        detail = info
        onStatusChanged?.invoke(getStatusJson())
    }
}
