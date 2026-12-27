#include <jni.h>
#include <stdint.h>
#include <stdlib.h>
#include "digest.h"

#define BRIDGE(name) Java_com_wushizip_core_PortableChecksums_##name
JNIEXPORT void JNICALL BRIDGE(init)(JNIEnv *env, jclass cls) { wz_init(); }
JNIEXPORT jstring JNICALL BRIDGE(name)(JNIEnv *env, jclass cls, jint index) {
    const char *id = wz_name(index);
    return id ? (*env)->NewStringUTF(env,id) : NULL;
}
JNIEXPORT jlong JNICALL BRIDGE(open)(JNIEnv *env, jclass cls, jint index, jbyteArray filename, jlong length) {
    if (!filename) return 0;
    jsize size = (*env)->GetArrayLength(env,filename);
    char *utf8 = calloc((size_t)size+1,1);
    if (!utf8) return 0;
    (*env)->GetByteArrayRegion(env,filename,0,size,(jbyte*)utf8);
    context *ctx = (*env)->ExceptionCheck(env) ? NULL : wz_open(index,utf8,length);
    free(utf8);
    return (jlong)(intptr_t)ctx;
}
JNIEXPORT jint JNICALL BRIDGE(update)(JNIEnv *env, jclass cls, jlong ptr, jbyteArray input, jint count) {
    if (!input || count<0 || count>(*env)->GetArrayLength(env,input)) return -1;
    jbyte *data = (*env)->GetByteArrayElements(env,input,NULL);
    if (!data) return -1;
    int status = wz_update((context*)(intptr_t)ptr,(unsigned char*)data,count);
    (*env)->ReleaseByteArrayElements(env,input,data,JNI_ABORT);
    return status;
}
JNIEXPORT jstring JNICALL BRIDGE(finish)(JNIEnv *env, jclass cls, jlong ptr) {
    char result[129]={0};
    int len=wz_final((context*)(intptr_t)ptr,result);
    return len>0 && len<=128 ? (*env)->NewStringUTF(env,result) : NULL;
}
JNIEXPORT void JNICALL BRIDGE(close)(JNIEnv *env, jclass cls, jlong ptr) {
    wz_close((context*)(intptr_t)ptr);
}
