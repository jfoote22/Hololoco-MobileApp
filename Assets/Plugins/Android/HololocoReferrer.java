// Which counter card brought an install: Google Play passes the store link's "referrer"
// (counter=<code>, from hololoco.com/c/<code>) to the app once, through the Install Referrer
// API. The app (Scripts/Arrival.cs) asks for it on first launch and reads the answer here.

package com.hololoco.plugin;

import android.content.Context;
import android.content.SharedPreferences;

import com.android.installreferrer.api.InstallReferrerClient;
import com.android.installreferrer.api.InstallReferrerStateListener;

public final class HololocoReferrer {
    private HololocoReferrer() {}

    static SharedPreferences prefs(Context c) {
        return c.getSharedPreferences("hololoco_referrer", Context.MODE_PRIVATE);
    }

    /** Starts asking Google Play; the answer lands in get() a moment later. */
    public static void fetch(Context c) {
        final Context app = c.getApplicationContext();
        if (prefs(app).getBoolean("done", false)) return;
        final InstallReferrerClient client = InstallReferrerClient.newBuilder(app).build();
        client.startConnection(new InstallReferrerStateListener() {
            @Override
            public void onInstallReferrerSetupFinished(int code) {
                String referrer = "";
                try {
                    if (code == InstallReferrerClient.InstallReferrerResponse.OK)
                        referrer = client.getInstallReferrer().getInstallReferrer();
                } catch (Exception e) {
                    // No referrer: installed some other way.
                }
                prefs(app).edit().putString("referrer", referrer == null ? "" : referrer).putBoolean("done", true).apply();
                client.endConnection();
            }

            @Override
            public void onInstallReferrerServiceDisconnected() {
                // Asked again on the next launch.
            }
        });
    }

    /** The referrer, "" when there was none, or null while Play hasn't answered. */
    public static String get(Context c) {
        SharedPreferences p = prefs(c.getApplicationContext());
        return p.getBoolean("done", false) ? p.getString("referrer", "") : null;
    }
}
