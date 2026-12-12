package com.cardroid.remote

import android.Manifest
import android.annotation.SuppressLint
import android.app.ActivityManager
import android.app.admin.DevicePolicyManager
import android.content.BroadcastReceiver
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.PackageManager
import android.graphics.Color
import android.graphics.Rect
import android.os.BatteryManager
import android.os.Build
import android.os.Bundle
import android.view.View
import android.view.ViewTreeObserver
import android.view.WindowManager
import android.widget.FrameLayout
import android.webkit.WebResourceRequest
import android.webkit.WebResourceResponse
import android.webkit.WebSettings
import android.webkit.WebView
import android.webkit.WebViewClient
import androidx.appcompat.app.AppCompatActivity
import androidx.core.app.ActivityCompat
import androidx.core.content.ContextCompat
import androidx.webkit.WebViewAssetLoader
import org.json.JSONObject

class MainActivity : AppCompatActivity() {

    private lateinit var webView: WebView
    private lateinit var rootContainer: FrameLayout
    @Volatile private var assetLoader: WebViewAssetLoader? = null
    private var kioskLocked = false
    private var lastImeInset = 0
    private var layoutListener: ViewTreeObserver.OnGlobalLayoutListener? = null

    private val powerReceiver = object : BroadcastReceiver() {
        override fun onReceive(context: Context?, intent: Intent?) {
            updateScreenStayOn()
        }
    }

    @SuppressLint("SetJavaScriptEnabled")
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)

        // Allow showing over lock screen when car ignition turns on
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O_MR1) {
            setShowWhenLocked(true)
            setTurnScreenOn(true)
        }
        window.addFlags(WindowManager.LayoutParams.FLAG_DRAWS_SYSTEM_BAR_BACKGROUNDS)
        window.statusBarColor = Color.TRANSPARENT
        window.navigationBarColor = Color.TRANSPARENT

        // Start persistent Bluetooth service
        val svcIntent = Intent(this, CardroidForegroundService::class.java)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            startForegroundService(svcIntent)
        } else {
            startService(svcIntent)
        }

        // Request Android 12+ Bluetooth permissions if applicable (Android 10 grants via manifest)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
            val needed = arrayOf(
                Manifest.permission.BLUETOOTH_CONNECT,
                Manifest.permission.BLUETOOTH_SCAN
            ).filter { ContextCompat.checkSelfPermission(this, it) != PackageManager.PERMISSION_GRANTED }
            if (needed.isNotEmpty()) {
                ActivityCompat.requestPermissions(this, needed.toTypedArray(), 101)
            }
        }

        rebuildAssetLoader()

        webView = WebView(this).apply {
            setBackgroundColor(Color.BLACK)
            overScrollMode = View.OVER_SCROLL_NEVER
            settings.javaScriptEnabled = true
            settings.domStorageEnabled = true
            settings.mediaPlaybackRequiresUserGesture = false
            settings.cacheMode = WebSettings.LOAD_NO_CACHE
            settings.allowFileAccess = false
            settings.allowContentAccess = false
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                isForceDarkAllowed = false
                @Suppress("DEPRECATION")
                settings.forceDark = WebSettings.FORCE_DARK_OFF
            }
            addJavascriptInterface(WebBridge(this@MainActivity), "CardroidNative")
            webViewClient = object : WebViewClient() {
                override fun shouldInterceptRequest(
                    view: WebView,
                    request: WebResourceRequest
                ): WebResourceResponse? {
                    return assetLoader?.shouldInterceptRequest(request.url)
                }

                override fun onPageFinished(view: WebView?, url: String?) {
                    super.onPageFinished(view, url)
                    pushStatusToJs(CardroidTransportManager.getStatusJson(isKioskLocked()))
                }
            }
        }
        rootContainer = FrameLayout(this).apply {
            setBackgroundColor(Color.BLACK)
            addView(
                webView,
                FrameLayout.LayoutParams(
                    FrameLayout.LayoutParams.MATCH_PARENT,
                    FrameLayout.LayoutParams.MATCH_PARENT
                )
            )
        }
        setContentView(rootContainer)

        // Resize WebView cleanly above Android soft keyboard even in IMMERSIVE_STICKY fullscreen!
        layoutListener = ViewTreeObserver.OnGlobalLayoutListener {
            val rect = Rect()
            window.decorView.getWindowVisibleDisplayFrame(rect)
            val totalHeight = window.decorView.rootView.height
            val keyboardHeight = totalHeight - rect.bottom
            val inset = if (keyboardHeight > totalHeight * 0.15) keyboardHeight else 0
            if (inset != lastImeInset) {
                lastImeInset = inset
                val lp = webView.layoutParams as FrameLayout.LayoutParams
                lp.bottomMargin = inset
                webView.layoutParams = lp
            }
        }
        rootContainer.viewTreeObserver.addOnGlobalLayoutListener(layoutListener)

        OtaManager.onUiUpdated = {
            runOnUiThread {
                rebuildAssetLoader()
                if (::webView.isInitialized) {
                    webView.loadUrl("https://appassets.androidplatform.net/assets/www/remote.html?t=${System.currentTimeMillis()}")
                }
            }
        }

        CardroidTransportManager.init(this)
        CardroidTransportManager.onMessage = { json -> pushMessageToJs(json) }
        CardroidTransportManager.onStatusChanged = { statusJson -> pushStatusToJs(statusJson) }

        webView.loadUrl("https://appassets.androidplatform.net/assets/www/remote.html")

        val filter = IntentFilter().apply {
            addAction(Intent.ACTION_POWER_CONNECTED)
            addAction(Intent.ACTION_POWER_DISCONNECTED)
        }
        registerReceiver(powerReceiver, filter)
        updateScreenStayOn()
        enterKioskIfDeviceOwner()
    }

    private fun rebuildAssetLoader() {
        val builder = WebViewAssetLoader.Builder()
        val otaDir = OtaManager.getActiveOtaUiDir(this)
        if (otaDir != null) {
            val canonicalRoot = otaDir.canonicalPath + java.io.File.separator
            builder.addPathHandler("/assets/www/", WebViewAssetLoader.PathHandler { relPath ->
                try {
                    val clean = relPath.substringBefore('?').substringBefore('#').trimStart('/')
                    val file = java.io.File(otaDir, clean)
                    if (!file.canonicalPath.startsWith(canonicalRoot) || !file.isFile) {
                        return@PathHandler null
                    }
                    val mime = when (file.extension.lowercase()) {
                        "html", "htm" -> "text/html"
                        "js", "mjs" -> "application/javascript"
                        "css" -> "text/css"
                        "json" -> "application/json"
                        "svg" -> "image/svg+xml"
                        "png" -> "image/png"
                        "jpg", "jpeg" -> "image/jpeg"
                        "webp" -> "image/webp"
                        "woff2" -> "font/woff2"
                        else -> "application/octet-stream"
                    }
                    WebResourceResponse(mime, "UTF-8", java.io.FileInputStream(file))
                } catch (_: Exception) {
                    null
                }
            })
        }
        builder.addPathHandler("/assets/", WebViewAssetLoader.AssetsPathHandler(this))
        assetLoader = builder.build()
    }

    override fun onResume() {
        super.onResume()
        applyImmersiveMode()
        updateScreenStayOn()
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (hasFocus) applyImmersiveMode()
    }

    @Suppress("DEPRECATION")
    private fun applyImmersiveMode() {
        window.decorView.systemUiVisibility = (
            View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY
                or View.SYSTEM_UI_FLAG_LAYOUT_STABLE
                or View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION
                or View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN
                or View.SYSTEM_UI_FLAG_HIDE_NAVIGATION
                or View.SYSTEM_UI_FLAG_FULLSCREEN
        )
    }

    private fun updateScreenStayOn() {
        val batteryIntent = registerReceiver(null, IntentFilter(Intent.ACTION_BATTERY_CHANGED))
        val plugged = batteryIntent?.getIntExtra(BatteryManager.EXTRA_PLUGGED, 0) ?: 0
        if (plugged != 0) {
            window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        } else {
            window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        }
    }

    private fun enterKioskIfDeviceOwner() {
        try {
            val dpm = getSystemService(Context.DEVICE_POLICY_SERVICE) as DevicePolicyManager
            val admin = ComponentName(this, CardroidDeviceAdminReceiver::class.java)
            if (dpm.isDeviceOwnerApp(packageName)) {
                dpm.setLockTaskPackages(admin, arrayOf(packageName))
                startLockTask()
                kioskLocked = true
            }
        } catch (_: Exception) {}
    }

    fun isKioskLocked(): Boolean {
        return try {
            val am = getSystemService(Context.ACTIVITY_SERVICE) as ActivityManager
            am.lockTaskModeState != ActivityManager.LOCK_TASK_MODE_NONE
        } catch (_: Exception) {
            kioskLocked
        }
    }

    fun exitKioskMode() {
        try {
            stopLockTask()
            kioskLocked = false
        } catch (_: Exception) {}
    }

    @Deprecated("Deprecated in Java")
    override fun onBackPressed() {
        // Ignore system back button in car remote mode so accidental edge swipes never exit the app
        CardroidTransportManager.sendLine("""{"type":"input.key","payload":{"key":"back"}}""")
    }

    private fun pushMessageToJs(json: String) {
        val escaped = JSONObject.quote(json)
        runOnUiThread {
            if (::webView.isInitialized) {
                webView.evaluateJavascript("window.__cardroidOnMessage && window.__cardroidOnMessage($escaped);", null)
            }
        }
    }

    private fun pushStatusToJs(statusJson: String) {
        val escaped = JSONObject.quote(statusJson)
        runOnUiThread {
            if (::webView.isInitialized) {
                webView.evaluateJavascript("window.__cardroidOnStatus && window.__cardroidOnStatus($escaped);", null)
            }
        }
    }

    override fun onDestroy() {
        try {
            layoutListener?.let { rootContainer.viewTreeObserver.removeOnGlobalLayoutListener(it) }
        } catch (_: Exception) {}
        try { unregisterReceiver(powerReceiver) } catch (_: Exception) {}
        super.onDestroy()
    }
}
