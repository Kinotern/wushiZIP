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
        String name="讲义 日本語.ZIP";
        if(!new FileQuery("^讲义 (日本語|英文)\\.zip$",false,true,true).matches(name,name)
            || new FileQuery("\\.zip$",true,false,true).matches(name,name)
            || !new FileQuery("日本",false,false,true).matches(name,name)
            || !new FileQuery("\\.\\d{3}$",false,true,true).matches("a.001","a.001")
            || new FileQuery(".*",false,true,true).matches("a.txt","a.txt"))throw new AssertionError("regex");
        try { new FileQuery("[",false,false,true); throw new AssertionError("invalid regex"); }
        catch(java.util.regex.PatternSyntaxException expected) { }
        System.out.println("Android filename search passed");
    }
}
