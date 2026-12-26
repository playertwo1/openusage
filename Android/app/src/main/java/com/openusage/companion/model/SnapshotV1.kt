package com.openusage.companion.model

import org.json.JSONArray
import org.json.JSONObject
import java.time.Duration
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.util.Locale

enum class LimitKind(
    val wireName: String,
) {
    SESSION("session"),
    WEEKLY("weekly"),
    GROUP("group"),
    OTHER("other"),
    ;

    companion object {
        fun fromWire(value: String): LimitKind? = entries.firstOrNull { it.wireName == value }
    }
}

enum class LimitStatus(
    val wireName: String,
) {
    CURRENT("current"),
    STALE("stale"),
    UNAVAILABLE("unavailable"),
    ;

    companion object {
        fun fromWire(value: String): LimitStatus? = entries.firstOrNull { it.wireName == value }
    }
}

data class LimitSnapshot(
    val metricId: String,
    val kind: LimitKind,
    val label: String,
    val usedPercent: Double?,
    val observedAt: Instant?,
    val resetsAt: Instant?,
    val windowId: String?,
    val status: LimitStatus,
) {
    fun effectiveStatus(
        now: Instant,
        ttl: Duration? = DEFAULT_SNAPSHOT_TTL,
        connectionOnline: Boolean = true,
    ): LimitStatus {
        if (status == LimitStatus.UNAVAILABLE || usedPercent == null || observedAt == null) {
            return LimitStatus.UNAVAILABLE
        }
        if (!connectionOnline || status == LimitStatus.STALE) {
            return LimitStatus.STALE
        }
        // Inconsistent future timestamp (>60s clock skew) or expired TTL degrades to STALE.
        if (observedAt.isAfter(now.plusSeconds(60)) || (ttl != null && Duration.between(observedAt, now) > ttl)) {
            return LimitStatus.STALE
        }
        return LimitStatus.CURRENT
    }
}

sealed interface AccountSummaryQuota {
    data class Available(
        val limit: LimitSnapshot,
        val effectiveStatus: LimitStatus,
        val subtitle: String,
    ) : AccountSummaryQuota

    data class Unavailable(
        val subtitle: String,
    ) : AccountSummaryQuota
}

data class AccountSnapshot(
    val accountId: String,
    val provider: String,
    val label: String,
    val limits: List<LimitSnapshot>,
) {
    fun selectSummaryQuota(
        now: Instant,
        zoneId: ZoneId,
        ttl: Duration? = DEFAULT_SNAPSHOT_TTL,
        connectionOnline: Boolean = true,
    ): AccountSummaryQuota {
        if (limits.isEmpty()) {
            return AccountSummaryQuota.Unavailable("Sem cotas informadas")
        }
        if (provider == "antigravity") {
            val evaluated = limits.map { it to it.effectiveStatus(now, ttl, connectionOnline) }
            val bestCurrent =
                evaluated
                    .filter { (limit, st) -> st == LimitStatus.CURRENT && limit.usedPercent != null }
                    .maxByOrNull { (limit, _) -> limit.usedPercent ?: -1.0 }
            if (bestCurrent != null) {
                return AccountSummaryQuota.Available(
                    limit = bestCurrent.first,
                    effectiveStatus = LimitStatus.CURRENT,
                    subtitle = "Maior uso: ${bestCurrent.first.label}",
                )
            }
            val bestStale =
                evaluated
                    .filter { (limit, st) -> st == LimitStatus.STALE && limit.usedPercent != null }
                    .maxByOrNull { (limit, _) -> limit.usedPercent ?: -1.0 }
            if (bestStale != null) {
                return AccountSummaryQuota.Available(
                    limit = bestStale.first,
                    effectiveStatus = LimitStatus.STALE,
                    subtitle = "Maior uso: ${bestStale.first.label}",
                )
            }
            return AccountSummaryQuota.Unavailable("Indisponível")
        }

        val chosen = limits.firstOrNull { it.kind == LimitKind.SESSION } ?: limits.first()
        val effective = chosen.effectiveStatus(now, ttl, connectionOnline)
        if (effective == LimitStatus.UNAVAILABLE) {
            return AccountSummaryQuota.Unavailable("${chosen.label} · Indisponível")
        }
        val shortWindow = if (chosen.metricId == "5h") "5 h" else chosen.label
        val resetPart =
            chosen.resetsAt
                ?.let {
                    " · renova ${SnapshotFormatting.formatResetInline(it, now, zoneId)}"
                }.orEmpty()
        return AccountSummaryQuota.Available(
            limit = chosen,
            effectiveStatus = effective,
            subtitle = "$shortWindow$resetPart",
        )
    }
}

data class ProviderAccountGroup(
    val provider: String,
    val accounts: List<AccountSnapshot>,
)

sealed interface SnapshotFreshnessTtl {
    /** Host omitted staleTtlSeconds; fall back to DEFAULT_SNAPSHOT_TTL. */
    data object Default : SnapshotFreshnessTtl

    /** Host sent staleTtlSeconds: null (manual mode); age-based expiration is disabled. */
    data object Unlimited : SnapshotFreshnessTtl

    /** Host sent a positive integer staleTtlSeconds (clamped to MAX_SNAPSHOT_TTL_SECONDS). */
    data class Fixed(
        val duration: Duration,
    ) : SnapshotFreshnessTtl
}

data class SnapshotV1(
    val schemaVersion: Int,
    val generatedAt: Instant,
    val accounts: List<AccountSnapshot>,
    val freshnessTtl: SnapshotFreshnessTtl = SnapshotFreshnessTtl.Default,
) {
    fun effectiveTtl(fallback: Duration = DEFAULT_SNAPSHOT_TTL): Duration? =
        when (val ttl = freshnessTtl) {
            SnapshotFreshnessTtl.Default -> fallback
            SnapshotFreshnessTtl.Unlimited -> null
            is SnapshotFreshnessTtl.Fixed -> ttl.duration
        }

    /** Groups accounts by provider preserving exact first-seen provider and account order. */
    fun groupedByProvider(): List<ProviderAccountGroup> {
        val map = LinkedHashMap<String, MutableList<AccountSnapshot>>()
        for (account in accounts) {
            map.getOrPut(account.provider) { mutableListOf() }.add(account)
        }
        return map.entries.map { (provider, list) -> ProviderAccountGroup(provider, list.toList()) }
    }

    fun latestObservedAt(): Instant? =
        accounts
            .asSequence()
            .flatMap { it.limits.asSequence() }
            .mapNotNull { it.observedAt }
            .maxOrNull()
}

sealed interface SnapshotParseResult {
    data class Success(
        val snapshot: SnapshotV1,
    ) : SnapshotParseResult

    data class UnsupportedMajorVersion(
        val version: Int,
    ) : SnapshotParseResult

    data class Invalid(
        val reason: String,
    ) : SnapshotParseResult
}

object SnapshotFormatting {
    private val timeFormatter = DateTimeFormatter.ofPattern("HH:mm", Locale.forLanguageTag("pt-BR"))
    private val dateTimeFormatter = DateTimeFormatter.ofPattern("dd/MM 'às' HH:mm", Locale.forLanguageTag("pt-BR"))

    fun formatPercentExact(value: Double): String {
        val roundedInt = value.toInt()
        return if (kotlin.math.abs(value - roundedInt.toDouble()) < 0.0001) {
            "$roundedInt%"
        } else {
            String.format(Locale.forLanguageTag("pt-BR"), "%.1f%%", value)
        }
    }

    fun formatClockTime(
        instant: Instant,
        zoneId: ZoneId,
    ): String = instant.atZone(zoneId).format(timeFormatter)

    fun formatResetInline(
        resetsAt: Instant,
        now: Instant,
        zoneId: ZoneId,
    ): String {
        val resetZoned = resetsAt.atZone(zoneId)
        val nowZoned = now.atZone(zoneId)
        return if (resetZoned.toLocalDate() == nowZoned.toLocalDate()) {
            "às ${resetZoned.format(timeFormatter)}"
        } else {
            "em ${resetZoned.format(dateTimeFormatter)}"
        }
    }

    fun formatResetDetail(
        resetsAt: Instant?,
        now: Instant,
        zoneId: ZoneId,
    ): String {
        if (resetsAt == null) return "Renovação não informada"
        val resetZoned = resetsAt.atZone(zoneId)
        val nowZoned = now.atZone(zoneId)
        return if (resetZoned.toLocalDate() == nowZoned.toLocalDate()) {
            "Renova hoje às ${resetZoned.format(timeFormatter)}"
        } else {
            "Renova em ${resetZoned.format(dateTimeFormatter)}"
        }
    }
}

val DEFAULT_SNAPSHOT_TTL: Duration = Duration.ofMinutes(20)
const val MAX_SNAPSHOT_TTL_SECONDS: Long = 24L * 60L * 60L

object SnapshotParser {
    private const val MAX_PAYLOAD_BYTES = 256 * 1024
    private const val MAX_ACCOUNTS = 100
    private const val MAX_LIMITS_PER_ACCOUNT = 50
    private val ID_REGEX = Regex("^[a-zA-Z0-9_:-]{1,100}$")
    private val LABEL_REGEX = Regex("^[^\\r\\n@]{1,64}$")
    private val ROOT_KEYS = setOf("schemaVersion", "generatedAt", "staleTtlSeconds", "accounts")
    private val ACCOUNT_KEYS = setOf("accountId", "provider", "label", "limits")
    private val LIMIT_KEYS =
        setOf(
            "metricId",
            "kind",
            "label",
            "usedPercent",
            "observedAt",
            "resetsAt",
            "windowId",
            "status",
        )

    fun serialize(snapshot: SnapshotV1): String {
        val accountsArray = JSONArray()
        for (account in snapshot.accounts) {
            val limitsArray = JSONArray()
            for (limit in account.limits) {
                val limitObj =
                    JSONObject()
                        .put("metricId", limit.metricId)
                        .put("kind", limit.kind.wireName)
                        .put("label", limit.label)
                        .put("usedPercent", limit.usedPercent ?: JSONObject.NULL)
                        .put("observedAt", limit.observedAt?.toString() ?: JSONObject.NULL)
                        .put("resetsAt", limit.resetsAt?.toString() ?: JSONObject.NULL)
                        .put("windowId", limit.windowId ?: JSONObject.NULL)
                        .put("status", limit.status.wireName)
                limitsArray.put(limitObj)
            }
            val accountObj =
                JSONObject()
                    .put("accountId", account.accountId)
                    .put("provider", account.provider)
                    .put("label", account.label)
                    .put("limits", limitsArray)
            accountsArray.put(accountObj)
        }
        val root =
            JSONObject()
                .put("schemaVersion", snapshot.schemaVersion)
                .put("generatedAt", snapshot.generatedAt.toString())
        when (val ttl = snapshot.freshnessTtl) {
            SnapshotFreshnessTtl.Default -> Unit
            SnapshotFreshnessTtl.Unlimited -> root.put("staleTtlSeconds", JSONObject.NULL)
            is SnapshotFreshnessTtl.Fixed -> root.put("staleTtlSeconds", ttl.duration.seconds)
        }
        return root
            .put("accounts", accountsArray)
            .toString()
    }

    fun parse(
        rawJson: String,
        strictFields: Boolean = true,
    ): SnapshotParseResult {
        if (rawJson.toByteArray(Charsets.UTF_8).size > MAX_PAYLOAD_BYTES) {
            return SnapshotParseResult.Invalid("Payload excede 256 KiB")
        }
        val root =
            try {
                JSONObject(rawJson)
            } catch (_: Exception) {
                return SnapshotParseResult.Invalid("JSON malformado")
            }

        if (!root.has("schemaVersion") || root.isNull("schemaVersion")) {
            return SnapshotParseResult.Invalid("schemaVersion ausente")
        }
        val versionValue = root.opt("schemaVersion")
        if (versionValue !is Number || versionValue.toDouble() != versionValue.toInt().toDouble()) {
            return SnapshotParseResult.Invalid("schemaVersion inválido")
        }
        val schemaVersion = versionValue.toInt()
        if (schemaVersion > 1) {
            return SnapshotParseResult.UnsupportedMajorVersion(schemaVersion)
        }
        if (schemaVersion != 1) {
            return SnapshotParseResult.Invalid("schemaVersion deve ser 1")
        }
        if (strictFields && !onlyAllowedKeys(root, ROOT_KEYS)) {
            return SnapshotParseResult.Invalid("Campo não permitido na raiz do contrato")
        }

        val generatedAt =
            parseInstantRequired(root, "generatedAt")
                ?: return SnapshotParseResult.Invalid("generatedAt inválido")

        val freshnessTtl =
            parseFreshnessTtl(root)
                ?: return SnapshotParseResult.Invalid("staleTtlSeconds inválido")

        val accountsArray =
            root.optJSONArray("accounts")
                ?: return SnapshotParseResult.Invalid("accounts ausente")
        if (accountsArray.length() > MAX_ACCOUNTS) {
            return SnapshotParseResult.Invalid("Quantidade de contas excede limite")
        }

        val seenAccountIds = HashSet<String>()
        val accounts = ArrayList<AccountSnapshot>(accountsArray.length())

        for (i in 0 until accountsArray.length()) {
            val accObj =
                accountsArray.optJSONObject(i)
                    ?: return SnapshotParseResult.Invalid("Conta inválida no índice $i")
            if (strictFields && !onlyAllowedKeys(accObj, ACCOUNT_KEYS)) {
                return SnapshotParseResult.Invalid("Campo não permitido na conta $i")
            }
            val accountId =
                accObj
                    .optStrictString("accountId")
                    ?.takeIf { ID_REGEX.matches(it) }
                    ?: return SnapshotParseResult.Invalid("accountId inválido")
            if (!seenAccountIds.add(accountId)) {
                return SnapshotParseResult.Invalid("accountId duplicado: $accountId")
            }
            val provider =
                accObj
                    .optStrictString("provider")
                    ?.takeIf { ID_REGEX.matches(it) }
                    ?: return SnapshotParseResult.Invalid("provider inválido")
            val label =
                accObj
                    .optStrictString("label")
                    ?.takeIf { LABEL_REGEX.matches(it) }
                    ?: return SnapshotParseResult.Invalid("label de conta inválido")

            val limitsArray =
                accObj.optJSONArray("limits")
                    ?: return SnapshotParseResult.Invalid("limits ausente em $accountId")
            if (limitsArray.length() > MAX_LIMITS_PER_ACCOUNT) {
                return SnapshotParseResult.Invalid("Quantidade de métricas excede limite em $accountId")
            }

            val seenMetricIds = HashSet<String>()
            val limits = ArrayList<LimitSnapshot>(limitsArray.length())
            for (j in 0 until limitsArray.length()) {
                val limObj =
                    limitsArray.optJSONObject(j)
                        ?: return SnapshotParseResult.Invalid("Métrica inválida em $accountId[$j]")
                if (strictFields && !onlyAllowedKeys(limObj, LIMIT_KEYS)) {
                    return SnapshotParseResult.Invalid("Campo proibido na métrica $accountId[$j]")
                }
                for (req in LIMIT_KEYS) {
                    if (!limObj.has(req)) {
                        return SnapshotParseResult.Invalid("Campo obrigatório $req ausente em $accountId[$j]")
                    }
                }
                val metricId =
                    limObj
                        .optStrictString("metricId")
                        ?.takeIf { ID_REGEX.matches(it) }
                        ?: return SnapshotParseResult.Invalid("metricId inválido em $accountId")
                if (!seenMetricIds.add(metricId)) {
                    return SnapshotParseResult.Invalid("metricId duplicado: $metricId")
                }
                val kind =
                    limObj
                        .optStrictString("kind")
                        ?.let { LimitKind.fromWire(it) }
                        ?: return SnapshotParseResult.Invalid("kind inválido em $accountId/$metricId")
                val metricLabel =
                    limObj
                        .optStrictString("label")
                        ?.takeIf { LABEL_REGEX.matches(it) }
                        ?: return SnapshotParseResult.Invalid("label inválido em $accountId/$metricId")
                val status =
                    limObj
                        .optStrictString("status")
                        ?.let { LimitStatus.fromWire(it) }
                        ?: return SnapshotParseResult.Invalid("status inválido em $accountId/$metricId")

                val usedPercent: Double? =
                    if (limObj.isNull("usedPercent")) {
                        null
                    } else {
                        val raw = limObj.opt("usedPercent")
                        if (raw !is Number) return SnapshotParseResult.Invalid("usedPercent não numérico")
                        val d = raw.toDouble()
                        if (!d.isFinite() || d < 0.0 || d > 100.0) {
                            return SnapshotParseResult.Invalid("usedPercent fora de 0..100")
                        }
                        d
                    }

                val observedAt: Instant? =
                    if (limObj.isNull("observedAt")) {
                        null
                    } else {
                        parseInstantRequired(limObj, "observedAt")
                            ?: return SnapshotParseResult.Invalid("observedAt inválido")
                    }

                val resetsAt: Instant? =
                    if (limObj.isNull("resetsAt")) {
                        null
                    } else {
                        parseInstantRequired(limObj, "resetsAt")
                            ?: return SnapshotParseResult.Invalid("resetsAt inválido")
                    }

                val windowId: String? =
                    if (limObj.isNull("windowId")) {
                        null
                    } else {
                        limObj
                            .optStrictString("windowId")
                            ?.takeIf { ID_REGEX.matches(it) }
                            ?: return SnapshotParseResult.Invalid("windowId inválido")
                    }

                if (status == LimitStatus.UNAVAILABLE) {
                    if (usedPercent != null || observedAt != null) {
                        return SnapshotParseResult.Invalid(
                            "status unavailable exige usedPercent=null e observedAt=null",
                        )
                    }
                } else {
                    if (usedPercent == null || observedAt == null) {
                        return SnapshotParseResult.Invalid(
                            "status ${status.wireName} exige usedPercent e observedAt preenchidos",
                        )
                    }
                }

                limits.add(
                    LimitSnapshot(
                        metricId = metricId,
                        kind = kind,
                        label = metricLabel,
                        usedPercent = usedPercent,
                        observedAt = observedAt,
                        resetsAt = resetsAt,
                        windowId = windowId,
                        status = status,
                    ),
                )
            }
            accounts.add(AccountSnapshot(accountId, provider, label, limits))
        }

        return SnapshotParseResult.Success(SnapshotV1(schemaVersion, generatedAt, accounts, freshnessTtl))
    }

    private fun parseFreshnessTtl(root: JSONObject): SnapshotFreshnessTtl? {
        if (!root.has("staleTtlSeconds")) return SnapshotFreshnessTtl.Default
        if (root.isNull("staleTtlSeconds")) return SnapshotFreshnessTtl.Unlimited
        val raw = root.opt("staleTtlSeconds")
        val seconds: Long =
            when (raw) {
                is Int -> raw.toLong()
                is Long -> raw
                is Number -> {
                    val d = raw.toDouble()
                    if (!d.isFinite() || d != kotlin.math.floor(d)) return null
                    if (d <= 0.0) return null
                    if (d >= MAX_SNAPSHOT_TTL_SECONDS.toDouble()) MAX_SNAPSHOT_TTL_SECONDS else d.toLong()
                }
                else -> return null
            }
        if (seconds <= 0L) return null
        return SnapshotFreshnessTtl.Fixed(Duration.ofSeconds(seconds.coerceAtMost(MAX_SNAPSHOT_TTL_SECONDS)))
    }

    private fun onlyAllowedKeys(
        obj: JSONObject,
        allowed: Set<String>,
    ): Boolean {
        val keys = obj.keys()
        while (keys.hasNext()) {
            if (keys.next() !in allowed) return false
        }
        return true
    }

    private fun JSONObject.optStrictString(key: String): String? {
        if (!has(key) || isNull(key)) return null
        val v = opt(key)
        return v as? String
    }

    private fun parseInstantRequired(
        obj: JSONObject,
        key: String,
    ): Instant? {
        val raw = obj.optStrictString(key) ?: return null
        return try {
            Instant.parse(raw)
        } catch (_: Exception) {
            null
        }
    }
}
