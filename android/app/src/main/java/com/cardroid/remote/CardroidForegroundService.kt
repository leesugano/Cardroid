package com.cardroid.remote

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Intent
import android.os.Build
import android.os.IBinder

/**
 * Keeps the Bluetooth RFCOMM connection alive in the car even on MIUI's aggressive battery saver.
 */
class CardroidForegroundService : Service() {
    companion object {
        private const val CHANNEL_ID = "cardroid_link"
        private const val NOTIF_ID = 1042
    }

    override fun onCreate() {
        super.onCreate()
        createNotificationChannel()
        startForeground(NOTIF_ID, buildNotification())
        CardroidTransportManager.init(this)
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        return START_STICKY
    }

    override fun onBind(intent: Intent?): IBinder? = null

    private fun createNotificationChannel() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            val ch = NotificationChannel(
                CHANNEL_ID,
                "Conexão Cardroid",
                NotificationManager.IMPORTANCE_LOW
            )
            ch.description = "Mantém o controle Bluetooth conectado ao PC do carro"
            getSystemService(NotificationManager::class.java)?.createNotificationChannel(ch)
        }
    }

    private fun buildNotification(): Notification {
        val tapIntent = Intent(this, MainActivity::class.java)
        val pi = PendingIntent.getActivity(
            this, 0, tapIntent,
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
        )
        return Notification.Builder(this, CHANNEL_ID)
            .setContentTitle("Cardroid Remote")
            .setContentText("Controle automotivo ativo")
            .setSmallIcon(R.drawable.ic_launcher_cardroid)
            .setContentIntent(pi)
            .setOngoing(true)
            .build()
    }
}
