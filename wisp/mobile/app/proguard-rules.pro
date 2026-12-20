# Add project specific ProGuard rules here.
# You can control the set of applied configuration files using the
# proguardFiles setting in build.gradle.kts.
#
# For more details, see
#   https://developer.android.com/studio/build/jar-processing

# Keep Gson annotations
-keepattributes Signature
-keepattributes *Annotation*
-dontwarn com.google.gson.**

# Keep Retrofit interfaces
-keepinterface class * extends retrofit2.Call
