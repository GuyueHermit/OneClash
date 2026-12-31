package app.oneclash.ipc;

// v1. No caller-supplied path, arguments, address or package name.
interface ICore {
    String hello(int version, String nonce, IBinder lifetime);
    boolean probe(String nonce);
    void close(String nonce);
}
