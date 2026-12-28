package app.oneclash;

final class Native {
    static { System.loadLibrary("bridge"); }
    static native int start(String binary, String home, int input, int writer, int reader, int output, int tun, boolean check);
    static native int reap(int pid, int signal);
    private Native() {}
}
