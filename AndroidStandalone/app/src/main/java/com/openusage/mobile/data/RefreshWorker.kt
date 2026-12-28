package com.openusage.mobile.data

import android.content.Context
import androidx.work.CoroutineWorker
import androidx.work.WorkerParameters
import com.openusage.mobile.MobileApp

/** Keeps tokens fresh and the last snapshot recent while the app is closed. Failures show on the account's card. */
class RefreshWorker(
    context: Context,
    params: WorkerParameters,
) : CoroutineWorker(context, params) {
    override suspend fun doWork(): Result {
        (applicationContext as MobileApp).repository.refreshAll()
        return Result.success()
    }
}
