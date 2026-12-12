# kotlinx.serialization: keep generated serializers for the stored account list.
-keepattributes *Annotation*, InnerClasses
-keepclassmembers class com.openusage.mobile.core.** {
    *** Companion;
}
-keepclasseswithmembers class com.openusage.mobile.core.** {
    kotlinx.serialization.KSerializer serializer(...);
}
-keep,includedescriptorclasses class com.openusage.mobile.core.**$$serializer { *; }
