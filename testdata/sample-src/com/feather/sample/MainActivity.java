package com.feather.sample;

import android.app.Activity;
import android.graphics.Color;
import android.os.Build;
import android.os.Bundle;
import android.view.Gravity;
import android.widget.TextView;

/** Minimal launcher activity: large centered text on a dark background. */
public class MainActivity extends Activity {
    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);

        TextView text = new TextView(this);
        text.setTextColor(Color.WHITE);
        text.setTextSize(36f);
        text.setGravity(Gravity.CENTER);
        text.setText("Feather APK\nAndroid " + Build.VERSION.RELEASE
                + " (API " + Build.VERSION.SDK_INT + ")");

        setContentView(text);
        getWindow().getDecorView().setBackgroundColor(Color.DKGRAY);
    }
}
