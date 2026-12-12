package com.androidxyd.guest

import android.app.Service
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.os.IBinder

class ClipboardBridgeService : Service() {
    private var clipboardManager: ClipboardManager? = null

    private val listener = ClipboardManager.OnPrimaryClipChangedListener {
        // Host polls via `adb shell cmd clipboard get` when active; never log clipboard text.
    }

    override fun onCreate() {
        super.onCreate()
        clipboardManager = getSystemService(Context.CLIPBOARD_SERVICE) as? ClipboardManager
        clipboardManager?.addPrimaryClipChangedListener(listener)
    }

    override fun onDestroy() {
        clipboardManager?.removePrimaryClipChangedListener(listener)
        super.onDestroy()
    }

    override fun onBind(intent: Intent?): IBinder? = null
}
