package com.cardroid.remote

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent

/**
 * Automatically wakes and launches Cardroid Remote when the MI 8 Lite boots up
 * or receives USB charger power from the car ignition.
 */
class BootReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        val action = intent.action ?: return
        if (action == Intent.ACTION_BOOT_COMPLETED ||
            action == Intent.ACTION_POWER_CONNECTED ||
            action == Intent.ACTION_MY_PACKAGE_REPLACED
        ) {
            val launch = Intent(context, MainActivity::class.java).apply {
                addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP)
            }
            try {
                context.startActivity(launch)
            } catch (_: Exception) {}
        }
    }
}
