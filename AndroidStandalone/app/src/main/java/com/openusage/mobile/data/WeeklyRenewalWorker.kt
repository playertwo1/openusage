package com.openusage.mobile.data

import android.content.Context
import androidx.work.CoroutineWorker
import androidx.work.WorkerParameters
import com.openusage.mobile.MobileApp

/** Checks persisted weekly reset times without requiring a network connection. */
class WeeklyRenewalWorker(
    context: Context,
    params: WorkerParameters,
) : CoroutineWorker(context, params) {
    override suspend fun doWork(): Result {
        (applicationContext as MobileApp).repository.checkWeeklyRenewals()
        return Result.success()
    }
}
