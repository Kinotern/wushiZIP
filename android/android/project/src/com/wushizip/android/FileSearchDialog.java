package com.wushizip.android;

import android.app.Activity;
import android.app.AlertDialog;
import android.database.Cursor;
import android.net.Uri;
import android.os.CancellationSignal;
import android.os.OperationCanceledException;
import android.provider.DocumentsContract;
import android.provider.DocumentsContract.Document;
import android.view.ViewGroup;
import android.view.inputmethod.EditorInfo;
import android.widget.*;
import java.util.*;
import java.util.concurrent.Executor;
import java.util.function.BiConsumer;
import java.util.regex.PatternSyntaxException;

/** Search only the tree selected in the system picker. No file contents are read. */
final class FileSearchDialog {
    private final Activity activity;
    private final Uri tree;
    private final Executor worker;
    private final BiConsumer<Uri,String> add;
    private final EditText query;
    private final CheckBox recursive, matchCase, archives, path, regex;
    private final TextView status;
    private final ListView list;
    private final ArrayAdapter<Hit> adapter;
    private final AlertDialog dialog;
    private CancellationSignal running;
    private static final int LIMIT = 500;
    private static final String[] COLUMNS = {Document.COLUMN_DOCUMENT_ID, Document.COLUMN_DISPLAY_NAME, Document.COLUMN_MIME_TYPE, Document.COLUMN_SIZE};

    private static final class Hit {
        final String id, name, label;
        Hit(String id, String name, String label) { this.id=id; this.name=name; this.label=label; }
        public String toString() { return label; }
    }
    private CheckBox box(String text, LinearLayout row) {
        CheckBox box = new CheckBox(activity);
        box.setText(text); box.setTextSize(13);
        row.addView(box,new LinearLayout.LayoutParams(0,-2,1));
        return box;
    }
    FileSearchDialog(Activity activity, Uri tree, Executor worker, BiConsumer<Uri,String> add) {
        this.activity=activity; this.tree=tree; this.worker=worker; this.add=add;
        LinearLayout panel=new LinearLayout(activity); panel.setOrientation(LinearLayout.VERTICAL);
        int space=(int)(16*activity.getResources().getDisplayMetrics().density);
        panel.setPadding(space,space,space,0);
        TextView root=new TextView(activity); root.setText("查找范围："+DocumentsContract.getTreeDocumentId(tree)); panel.addView(root);
        query=new EditText(activity); query.setSingleLine(); query.setHint("文件名或通配符，如 课程 *.zip");
        query.setImeOptions(EditorInfo.IME_ACTION_SEARCH); panel.addView(query);
        LinearLayout first=new LinearLayout(activity),second=new LinearLayout(activity);
        recursive=box("包含子目录",first); recursive.setChecked(true); archives=box("常见归档 / 视频",first);
        matchCase=box("区分大小写",second); path=box("匹配相对路径",second);
        panel.addView(first); panel.addView(second);
        LinearLayout third=new LinearLayout(activity);
        regex=box("正则表达式",third); panel.addView(third);
        regex.setOnCheckedChangeListener((v,on)->query.setHint(on?"正则示例：\\.(zip|7z)$":"文件名或通配符，如 课程 *.zip"));
        status=new TextView(activity); status.setText("留空列出全部文件 · 可多选"); panel.addView(status);
        list=new ListView(activity); list.setChoiceMode(ListView.CHOICE_MODE_MULTIPLE);
        adapter=new ArrayAdapter<>(activity,android.R.layout.simple_list_item_multiple_choice);
        list.setAdapter(adapter); panel.addView(list,new LinearLayout.LayoutParams(-1,0,1));
        dialog=new AlertDialog.Builder(activity).setTitle("查找文件").setView(panel)
            .setNegativeButton("关闭",null).setNeutralButton("查找",null).setPositiveButton("添加所选",null).create();
        dialog.setOnDismissListener(d->stop()); dialog.show();
        dialog.getWindow().setLayout(ViewGroup.LayoutParams.MATCH_PARENT,ViewGroup.LayoutParams.MATCH_PARENT);
        dialog.getButton(AlertDialog.BUTTON_NEUTRAL).setOnClickListener(v->{if(running!=null)stop();else search();});
        dialog.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener(v->{
            if(list.getCheckedItemCount()==0){status.setText("请先勾选需要的文件");return;}
            for(int i=0;i<adapter.getCount();i++)if(list.isItemChecked(i)){
                Hit hit=adapter.getItem(i); add.accept(DocumentsContract.buildDocumentUriUsingTree(tree,hit.id),hit.name);
            }
            dialog.dismiss();
        });
        query.setOnEditorActionListener((v,action,event)->{if(action!=EditorInfo.IME_ACTION_SEARCH)return false;search();return true;});
        UiEffects.applyAll(dialog.getWindow().getDecorView());
    }
    private void stop(){
        if(running!=null){ running.cancel(); running=null; status.setText("已停止 · 保留 "+adapter.getCount()+" 条结果"); }
        dialog.getButton(AlertDialog.BUTTON_NEUTRAL).setText("查找");
    }
    private void search(){
        stop(); list.clearChoices(); adapter.clear();
        final String text=query.getText().toString();
        final boolean exact=matchCase.isChecked(), packed=archives.isChecked(), useRegex=regex.isChecked();
        final boolean nested=recursive.isChecked(), usePath=path.isChecked();
        final CancellationSignal signal=new CancellationSignal(); running=signal;
        status.setText("查找中…"); dialog.getButton(AlertDialog.BUTTON_NEUTRAL).setText("停止");
        worker.execute(()->{
            final FileQuery filter;
            try {
                filter=new FileQuery(text,exact,packed,useRegex);
            } catch(PatternSyntaxException e) {
                publish(signal,Collections.emptyList(),"正则表达式有误"+(e.getIndex()>=0?"（位置 "+e.getIndex()+"）":"")+"："+e.getDescription(),true);
                return;
            } catch(IllegalArgumentException | StackOverflowError e) {
                publish(signal,Collections.emptyList(),"正则表达式过长或过于复杂，请缩短到 1024 字符以内。",true);
                return;
            }
            ArrayDeque<Hit> queue=new ArrayDeque<>(); Set<String> visited=new HashSet<>();
            queue.add(new Hit(DocumentsContract.getTreeDocumentId(tree),"",""));
            List<Hit> batch=new ArrayList<>(); int skipped=0,found=0,scanned=0;
            try {
                while(!queue.isEmpty() && found<LIMIT){
                    signal.throwIfCanceled(); Hit dir=queue.remove(); if(!visited.add(dir.id))continue;
                    Uri children=DocumentsContract.buildChildDocumentsUriUsingTree(tree,dir.id);
                    try(Cursor cursor=activity.getContentResolver().query(children,COLUMNS,null,null,null,signal)){
                        if(cursor==null){skipped++; continue;}
                        while(found<LIMIT && cursor.moveToNext()){
                            signal.throwIfCanceled(); String id=cursor.getString(0),name=cursor.getString(1);
                            if(id==null||name==null)continue;
                            String relative=dir.label+name;
                            if(Document.MIME_TYPE_DIR.equals(cursor.getString(2))){
                                if(nested)queue.add(new Hit(id,name,relative+"/"));
                            }else{
                                scanned++;
                                if(filter.matches(name,usePath?relative:name)){
                                    String size=cursor.isNull(3)?"":" · "+android.text.format.Formatter.formatFileSize(activity,cursor.getLong(3));
                                    batch.add(new Hit(id,name,relative+size)); found++;
                                }
                                if(batch.size()>=32 || scanned%500==0){
                                    publish(signal,batch,"查找中 · 已扫描 "+scanned+" · 匹配 "+found,false);batch.clear();
                                }
                            }
                        }
                    }catch(OperationCanceledException e){return;}catch(RuntimeException e){skipped++;}
                }
                publish(signal,batch,(found==LIMIT?"已达到 500 项上限，请缩小范围":"已扫描 "+scanned+" · 匹配 "+found)+(skipped>0?" · 跳过 "+skipped+" 个目录":""),true);
            }catch(OperationCanceledException ignored){}
            catch(StackOverflowError e){publish(signal,Collections.emptyList(),"正则表达式过于复杂，请简化。",true);}
        });
    }
    private void publish(CancellationSignal signal,List<Hit> batch,String message,boolean done){
        List<Hit> snapshot=new ArrayList<>(batch);
        activity.runOnUiThread(()->{
            if(running!=signal||activity.isDestroyed())return;
            adapter.addAll(snapshot);status.setText(message);
            if(done){running=null;dialog.getButton(AlertDialog.BUTTON_NEUTRAL).setText("查找");}
        });
    }
}
