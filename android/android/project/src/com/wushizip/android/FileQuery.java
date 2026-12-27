package com.wushizip.android;

import java.util.Locale;
import java.util.regex.Pattern;

final class FileQuery {
    private static final Pattern ARCHIVE = Pattern.compile("\\.(zip|zipx|7z|rar|tar|gz|tgz|xz|txz|bz2|tbz2|zst|lz4|lz|lz5|liz|br|lpaq1|enc|mp4|mkv|001|iso|cab|apk|jar|exe|wim|arj|cpio)$",Pattern.CASE_INSENSITIVE);
    private final boolean matchCase, archives;
    private final String[] terms;
    private final Pattern pattern;
    FileQuery(String text, boolean matchCase, boolean archives){
        this(text,matchCase,archives,false);
    }
    FileQuery(String text, boolean matchCase, boolean archives, boolean regex){
        this.matchCase=matchCase; this.archives=archives;
        if(regex && text.length()>1024)throw new IllegalArgumentException("正则表达式不能超过 1024 个字符。");
        pattern=regex?Pattern.compile(text,matchCase?0:Pattern.CASE_INSENSITIVE|Pattern.UNICODE_CASE):null;
        terms=regex?new String[0]:normalize(text.trim()).split("\\s+");
    }
    private String normalize(String text){return matchCase?text:text.toLowerCase(Locale.ROOT);}
    boolean matches(String name, String target){
        if(archives&&!ARCHIVE.matcher(name).find())return false;
        if(pattern!=null)return pattern.matcher(target).find();
        String value=normalize(target);
        for(String term:terms){
            if(term.indexOf('*')<0 && term.indexOf('?')<0){ if(!value.contains(term))return false; }
            else if(!glob(term,value))return false;
        }
        return true;
    }
    private static boolean glob(String pattern,String value){
        int p=0,v=0,star=-1,retry=0;
        while(v<value.length()){
            if(p<pattern.length()&&pattern.charAt(p)=='*'){star=p++;retry=v;}
            else if(p<pattern.length()&&(pattern.charAt(p)=='?'||pattern.charAt(p)==value.charAt(v))){p++;v++;}
            else if(star>=0){p=star+1;v=++retry;}
            else return false;
        }
        while(p<pattern.length()&&pattern.charAt(p)=='*')p++;
        return p==pattern.length();
    }
}
