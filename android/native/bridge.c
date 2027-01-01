// Only launch the packaged engine. The configuration is sent through stdin.
// Keep Android's original descriptors close-on-exec, and explicitly duplicate
// stdin, the diagnostic pipe and the optional VpnService descriptor.
#include <jni.h>
#include <errno.h>
#include <fcntl.h>
#include <signal.h>
#include <sys/prctl.h>
#include <sys/wait.h>
#include <sys/resource.h>
#include <unistd.h>
#include <stdio.h>

JNIEXPORT jint JNICALL Java_app_oneclash_Native_start(JNIEnv *env, jclass clazz,
        jstring exe, jstring home, jint input, jint writer, jint reader, jint output, jint tun, jboolean validate) {
    (void)clazz;
    // Older ParcelFileDescriptor.createPipe() can return inheritable ends.
    // Inheriting writer would leave Mihomo waiting for EOF on stdin forever.
    // Prevent a probe from inheriting the live tunnel or its diagnostic pipe.
    const int ends[] = {input, writer, reader, output, tun};
    for (unsigned i = 0; i < sizeof ends / sizeof ends[0]; ++i) {
        if (ends[i] >= 0 && fcntl(ends[i], F_SETFD, FD_CLOEXEC) < 0) return -errno;
    }
    const char *bin = (*env)->GetStringUTFChars(env, exe, NULL);
    if (!bin) return -ENOMEM;
    const char *dir = (*env)->GetStringUTFChars(env, home, NULL);
    if (!dir) {
        (*env)->ReleaseStringUTFChars(env, exe, bin);
        return -ENOMEM;
    }
    char homevar[4096], tmpvar[4096];
    snprintf(homevar, sizeof homevar, "HOME=%s", dir);
    snprintf(tmpvar, sizeof tmpvar, "TMPDIR=%s", dir);
    char *args[] = { (char *)bin, "-d", (char *)dir, "-f", "-", validate ? "-t" : NULL, NULL };
    char *vars[] = { homevar, tmpvar, "PATH=/system/bin", "ANDROID_ROOT=/system", "ANDROID_DATA=/data",
                     "GOMAXPROCS=3", "GOMEMLIMIT=96MiB", "DISABLE_OVERRIDE_ANDROID_VPN=true", NULL };
    struct rlimit limit;
    if (getrlimit(RLIMIT_NOFILE, &limit) || limit.rlim_cur > 1048576) {
        (*env)->ReleaseStringUTFChars(env, home, dir);
        (*env)->ReleaseStringUTFChars(env, exe, bin);
        return -EMFILE;
    }
    pid_t owner = getpid();
    pid_t pid = fork();
    if (pid == 0) {
        // Do not call back into ART, allocate memory or take locks after fork.
        if (prctl(PR_SET_PDEATHSIG, SIGKILL, 0, 0, 0) || getppid() != owner) _exit(121);
        if (dup2(input, STDIN_FILENO) < 0 || dup2(output, STDOUT_FILENO) < 0 ||
            dup2(output, STDERR_FILENO) < 0 || (tun >= 0 && dup2(tun, 3) < 0)) _exit(122);
        if (tun == 3 && fcntl(3, F_SETFD, 0) < 0) _exit(123);
        // Other Java threads may open unrelated descriptors during fork.
        // Android seccomp profiles need not allow close_range(2).
        for (int fd = tun >= 0 ? 4 : 3; fd < (int)limit.rlim_cur; ++fd) close(fd);
        if (chdir(dir)) _exit(124);
        execve(bin, args, vars);
        _exit(126);
    }
    int result = pid < 0 ? -errno : pid;
    (*env)->ReleaseStringUTFChars(env, home, dir);
    (*env)->ReleaseStringUTFChars(env, exe, bin);
    return result;
}

JNIEXPORT jint JNICALL Java_app_oneclash_Native_reap(JNIEnv *env, jclass clazz, jint child, jint signal) {
    (void)env; (void)clazz;
    if (child <= 1) return -1;
    int status = 0;
    pid_t pid;
    do { pid = waitpid(child, &status, WNOHANG); } while (pid < 0 && errno == EINTR);
    if (pid < 0) return -1;
    if (pid > 0) return WIFEXITED(status) ? WEXITSTATUS(status) : 128 + WTERMSIG(status);
    // Only signal a child that waitpid just confirmed is still ours.
    if (signal == SIGTERM || signal == SIGKILL) kill(child, signal);
    return -2;
}
