// Nearby alerts while the app is closed, all on the phone:
//
//   * Places where the player holds coupons are geofences (about two minutes' walk across).
//     Walking into one shows "Your free dessert is 2 minutes away". Android watches them; the
//     location never leaves the phone.
//   * Every few hours a worker asks Hololoco for new deals near a rough spot (rounded to about
//     a kilometre) and tells the player about ones they haven't seen.
//
// The app (Scripts/Alerts.cs) calls the static methods here. Quiet from 9 pm to 9 am, and each
// place speaks at most once every 12 hours.

package com.hololoco.plugin;

import android.Manifest;
import android.app.Activity;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.PackageManager;
import android.location.Location;
import android.os.Build;

import androidx.annotation.NonNull;
import androidx.core.app.NotificationCompat;
import androidx.core.app.NotificationManagerCompat;
import androidx.core.content.ContextCompat;
import androidx.work.Constraints;
import androidx.work.ExistingPeriodicWorkPolicy;
import androidx.work.NetworkType;
import androidx.work.PeriodicWorkRequest;
import androidx.work.WorkManager;
import androidx.work.Worker;
import androidx.work.WorkerParameters;

import com.google.android.gms.location.Geofence;
import com.google.android.gms.location.GeofenceStatusCodes;
import com.google.android.gms.location.GeofencingClient;
import com.google.android.gms.location.GeofencingEvent;
import com.google.android.gms.location.GeofencingRequest;
import com.google.android.gms.location.LocationServices;
import com.google.android.gms.tasks.Tasks;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.BufferedReader;
import java.io.InputStreamReader;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Calendar;
import java.util.HashSet;
import java.util.List;
import java.util.Set;
import java.util.concurrent.TimeUnit;

public final class HololocoAlerts {
    static final String PREFS = "hololoco_alerts";
    static final String CHANNEL = "nearby";
    static final String WORK = "hololoco-deals";
    static final float RADIUS_M = 160f;
    static final long PLACE_QUIET_MS = 12L * 3600 * 1000;

    private HololocoAlerts() {}

    static SharedPreferences prefs(Context c) {
        return c.getSharedPreferences(PREFS, Context.MODE_PRIVATE);
    }

    /** Where the deals check asks: the project's address and its public key. */
    public static void configure(Context c, String supabaseUrl, String publishableKey) {
        prefs(c).edit().putString("url", supabaseUrl).putString("key", publishableKey).apply();
    }

    public static boolean canNotify(Context c) {
        return Build.VERSION.SDK_INT < 33
            || ContextCompat.checkSelfPermission(c, Manifest.permission.POST_NOTIFICATIONS) == PackageManager.PERMISSION_GRANTED;
    }

    public static boolean hasBackgroundLocation(Context c) {
        if (ContextCompat.checkSelfPermission(c, Manifest.permission.ACCESS_FINE_LOCATION) != PackageManager.PERMISSION_GRANTED) return false;
        return Build.VERSION.SDK_INT < 29
            || ContextCompat.checkSelfPermission(c, Manifest.permission.ACCESS_BACKGROUND_LOCATION) == PackageManager.PERMISSION_GRANTED;
    }

    public static void requestNotifications(Activity a) {
        if (Build.VERSION.SDK_INT >= 33 && !canNotify(a))
            a.requestPermissions(new String[] { Manifest.permission.POST_NOTIFICATIONS }, 7101);
    }

    /** Android 11+ sends people to Settings to choose "Allow all the time". */
    public static void requestBackgroundLocation(Activity a) {
        if (Build.VERSION.SDK_INT >= 29 && !hasBackgroundLocation(a))
            a.requestPermissions(new String[] { Manifest.permission.ACCESS_BACKGROUND_LOCATION }, 7102);
    }

    /**
     * The places to watch: a JSON array of { id, lat, lng, title, text }. Replaces the last
     * set. Android allows 100; the app sends the nearest.
     */
    @SuppressWarnings("MissingPermission")
    public static void setPlaces(Context c, String json) {
        GeofencingClient client = LocationServices.getGeofencingClient(c);
        client.removeGeofences(geofenceIntent(c));
        SharedPreferences.Editor edit = prefs(c).edit();
        for (String key : prefs(c).getAll().keySet())
            if (key.startsWith("place.")) edit.remove(key);
        List<Geofence> fences = new ArrayList<>();
        try {
            JSONArray places = new JSONArray(json);
            for (int i = 0; i < places.length() && fences.size() < 95; i++) {
                JSONObject p = places.getJSONObject(i);
                String id = p.getString("id");
                fences.add(new Geofence.Builder()
                    .setRequestId(id)
                    .setCircularRegion(p.getDouble("lat"), p.getDouble("lng"), RADIUS_M)
                    .setExpirationDuration(TimeUnit.DAYS.toMillis(7))
                    .setTransitionTypes(Geofence.GEOFENCE_TRANSITION_ENTER)
                    .setNotificationResponsiveness((int) TimeUnit.MINUTES.toMillis(2))
                    .build());
                edit.putString("place." + id, p.optString("title") + "\n" + p.optString("text"));
            }
        } catch (Exception e) {
            android.util.Log.w("HOLOLOCO", "alerts: bad places " + e);
        }
        edit.apply();
        if (fences.isEmpty() || !hasBackgroundLocation(c)) return;
        GeofencingRequest request = new GeofencingRequest.Builder()
            .setInitialTrigger(0) // not on arrival if already inside
            .addGeofences(fences)
            .build();
        client.addGeofences(request, geofenceIntent(c))
            .addOnFailureListener(e -> android.util.Log.w("HOLOLOCO", "alerts: geofences " + e));
    }

    /** Turns the every-few-hours check for new deals on or off. */
    public static void setDealsCheck(Context c, boolean on) {
        WorkManager work = WorkManager.getInstance(c);
        if (!on) {
            work.cancelUniqueWork(WORK);
            return;
        }
        PeriodicWorkRequest request = new PeriodicWorkRequest.Builder(DealsWorker.class, 4, TimeUnit.HOURS)
            .setConstraints(new Constraints.Builder().setRequiredNetworkType(NetworkType.CONNECTED).build())
            .build();
        work.enqueueUniquePeriodicWork(WORK, ExistingPeriodicWorkPolicy.KEEP, request);
    }

    /** Everything off: no places watched, no checks. */
    public static void stop(Context c) {
        setDealsCheck(c, false);
        LocationServices.getGeofencingClient(c).removeGeofences(geofenceIntent(c));
    }

    static PendingIntent geofenceIntent(Context c) {
        Intent intent = new Intent(c, GeofenceReceiver.class);
        int flags = PendingIntent.FLAG_UPDATE_CURRENT | (Build.VERSION.SDK_INT >= 31 ? PendingIntent.FLAG_MUTABLE : 0);
        return PendingIntent.getBroadcast(c, 7100, intent, flags);
    }

    static boolean quietNow() {
        int hour = Calendar.getInstance().get(Calendar.HOUR_OF_DAY);
        return hour >= 21 || hour < 9;
    }

    static void show(Context c, int id, String title, String text) {
        if (!canNotify(c)) return;
        NotificationManager manager = (NotificationManager) c.getSystemService(Context.NOTIFICATION_SERVICE);
        if (Build.VERSION.SDK_INT >= 26 && manager.getNotificationChannel(CHANNEL) == null) {
            NotificationChannel channel = new NotificationChannel(CHANNEL, "Nearby deals", NotificationManager.IMPORTANCE_DEFAULT);
            channel.setDescription("Coupons you hold, and new deals, when you're close by");
            manager.createNotificationChannel(channel);
        }
        Intent open = c.getPackageManager().getLaunchIntentForPackage(c.getPackageName());
        PendingIntent tap = open == null ? null
            : PendingIntent.getActivity(c, id, open, PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE);
        NotificationCompat.Builder b = new NotificationCompat.Builder(c, CHANNEL)
            .setSmallIcon(android.R.drawable.ic_dialog_map)
            .setContentTitle(title)
            .setContentText(text)
            .setStyle(new NotificationCompat.BigTextStyle().bigText(text))
            .setAutoCancel(true);
        if (tap != null) b.setContentIntent(tap);
        try {
            NotificationManagerCompat.from(c).notify(id, b.build());
        } catch (SecurityException e) {
            // Notifications were turned off in between.
        }
    }

    /** Walking into a place where you hold a coupon. */
    public static class GeofenceReceiver extends BroadcastReceiver {
        @Override
        public void onReceive(Context c, Intent intent) {
            GeofencingEvent event = GeofencingEvent.fromIntent(intent);
            if (event == null || event.hasError()) {
                if (event != null) android.util.Log.w("HOLOLOCO", "alerts: " + GeofenceStatusCodes.getStatusCodeString(event.getErrorCode()));
                return;
            }
            if (event.getGeofenceTransition() != Geofence.GEOFENCE_TRANSITION_ENTER || quietNow()) return;
            SharedPreferences p = prefs(c);
            long now = System.currentTimeMillis();
            for (Geofence g : event.getTriggeringGeofences()) {
                String id = g.getRequestId();
                String saved = p.getString("place." + id, null);
                if (saved == null || now - p.getLong("shown." + id, 0) < PLACE_QUIET_MS) continue;
                p.edit().putLong("shown." + id, now).apply();
                String[] parts = saved.split("\n", 2);
                show(c, id.hashCode(), parts[0], parts.length > 1 ? parts[1] : "");
                break;
            }
        }
    }

    /** Every few hours: new deals near where the phone last was. */
    public static class DealsWorker extends Worker {
        public DealsWorker(@NonNull Context context, @NonNull WorkerParameters params) {
            super(context, params);
        }

        @NonNull
        @Override
        @SuppressWarnings("MissingPermission")
        public Result doWork() {
            Context c = getApplicationContext();
            SharedPreferences p = prefs(c);
            String url = p.getString("url", null), key = p.getString("key", null);
            if (url == null || key == null || !hasBackgroundLocation(c) || quietNow()) return Result.success();
            try {
                Location here = Tasks.await(LocationServices.getFusedLocationProviderClient(c).getLastLocation(), 30, TimeUnit.SECONDS);
                if (here == null) return Result.success();
                // About a kilometre: all Hololoco ever learns of where you are from this.
                double lat = Math.round(here.getLatitude() * 100) / 100.0, lng = Math.round(here.getLongitude() * 100) / 100.0;
                JSONObject body = new JSONObject().put("lat", lat).put("lng", lng);
                String since = p.getString("since", null);
                if (since != null) body.put("since", since);
                String checked = new java.text.SimpleDateFormat("yyyy-MM-dd'T'HH:mm:ssXXX", java.util.Locale.US).format(new java.util.Date());
                JSONArray deals = new JSONArray(post(url + "/rest/v1/rpc/deals_near", key, body.toString()));
                Set<String> seen = new HashSet<>(p.getStringSet("seen", new HashSet<>()));
                List<JSONObject> fresh = new ArrayList<>();
                for (int i = 0; i < deals.length(); i++) {
                    JSONObject d = deals.getJSONObject(i);
                    if (seen.add(d.getString("id"))) fresh.add(d);
                }
                if (seen.size() > 300) seen.clear();
                p.edit().putStringSet("seen", seen).putString("since", checked).apply();
                if (!fresh.isEmpty()) {
                    JSONObject d = fresh.get(0);
                    String what = d.optString("savings", d.optString("title"));
                    String title = fresh.size() == 1 ? "New near you: " + what : fresh.size() + " new deals near you";
                    String text = fresh.size() == 1 ? "At " + d.optString("business") + ". Open Hololoco to find it."
                        : what + " at " + d.optString("business") + ", and more. Open Hololoco to find them.";
                    show(c, 7200, title, text);
                }
                return Result.success();
            } catch (Exception e) {
                android.util.Log.w("HOLOLOCO", "alerts: deals check " + e);
                return Result.retry();
            }
        }

        static String post(String address, String key, String json) throws Exception {
            HttpURLConnection http = (HttpURLConnection) new URL(address).openConnection();
            http.setRequestMethod("POST");
            http.setConnectTimeout(15000);
            http.setReadTimeout(20000);
            http.setRequestProperty("apikey", key);
            http.setRequestProperty("Content-Type", "application/json");
            http.setDoOutput(true);
            try (OutputStream out = http.getOutputStream()) {
                out.write(json.getBytes(StandardCharsets.UTF_8));
            }
            if (http.getResponseCode() >= 400) throw new Exception("HTTP " + http.getResponseCode());
            StringBuilder text = new StringBuilder();
            try (BufferedReader in = new BufferedReader(new InputStreamReader(http.getInputStream(), StandardCharsets.UTF_8))) {
                String line;
                while ((line = in.readLine()) != null) text.append(line);
            }
            return text.toString();
        }
    }
}
