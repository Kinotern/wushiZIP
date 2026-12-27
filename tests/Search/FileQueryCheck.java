package com.wushizip.android;

public final class FileQueryCheck {
    private static void check(String query, boolean exact, boolean archives, String path, boolean expected) {
        String name = path.substring(path.lastIndexOf('/')+1);
        if (new FileQuery(query,exact,archives).matches(name,path) != expected)
            throw new AssertionError(query + " / " + path);
    }
    public static void main(String[] args) {
        check("课程 *.zip", false, true, "课程/日本語.ZIP", true);
        check("*.zip", true, false, "日本語.ZIP", false);
        check("*.00?", false, true, "例子.7z.001", true);
        check("*.00?", false, false, "例子.7z.0001", false);
        check("[1]", false, false, "[1].txt", true);
        check("", false, true, "[1].txt", false);
        check("", false, false, "[1].txt", true);
        check("*a*b?c", false, false, "1a2a3b4c", true);
        System.out.println("Android filename search passed");
    }
}
