// Hololoco's iPhone code, called from C# (Scripts/Alerts.cs, Location.cs, Share.cs):
//
//   * Nearby alerts while the app is closed. iOS watches the places where the player holds
//     coupons (the nearest 20, its limit) and wakes the app on arrival, which shows "Your free
//     dessert is 2 minutes away". A background refresh now and then asks for new deals near a
//     rough spot (to about a kilometre). Quiet from 9 pm to 9 am; each place speaks at most
//     once every 12 hours. Everything about location stays on the phone.
//   * Whether the location is simulated by software (iOS 15+), for the mock-location check.
//   * Sharing a photo: saved to Photos, then the share sheet.
//
// The watcher is made when the app launches (+load), so a wake for a place in the background
// reaches it even before Unity's scripts run.

#import <Foundation/Foundation.h>
#import <UIKit/UIKit.h>
#import <CoreLocation/CoreLocation.h>
#import <UserNotifications/UserNotifications.h>
#import <BackgroundTasks/BackgroundTasks.h>

extern UIViewController *UnityGetGLViewController(void);

static NSString *const DealsTask = @"com.hololoco.app.deals";
static const CLLocationDistance Radius = 160;
static const NSTimeInterval PlaceQuiet = 12 * 3600;

@interface HololocoAlerts : NSObject <CLLocationManagerDelegate>
@property (nonatomic, strong) CLLocationManager *manager;
+ (instancetype)shared;
@end

@implementation HololocoAlerts

+ (instancetype)shared
{
    static HololocoAlerts *one;
    static dispatch_once_t once;
    dispatch_once(&once, ^{
        one = [HololocoAlerts new];
        one.manager = [CLLocationManager new];
        one.manager.delegate = one;
    });
    return one;
}

+ (void)load
{
    [[NSNotificationCenter defaultCenter] addObserverForName:UIApplicationDidFinishLaunchingNotification object:nil queue:nil
                                                  usingBlock:^(NSNotification *note) {
        [HololocoAlerts shared];
        if (@available(iOS 13.0, *)) {
            [[BGTaskScheduler sharedScheduler] registerForTaskWithIdentifier:DealsTask usingQueue:nil
                                                               launchHandler:^(BGTask *task) {
                [[HololocoAlerts shared] checkDeals:(BGAppRefreshTask *)task];
            }];
        }
    }];
}

static NSUserDefaults *Prefs(void) { return [NSUserDefaults standardUserDefaults]; }

static BOOL QuietNow(void)
{
    NSInteger hour = [[NSCalendar currentCalendar] component:NSCalendarUnitHour fromDate:[NSDate date]];
    return hour >= 21 || hour < 9;
}

static void Show(NSString *identifier, NSString *title, NSString *body)
{
    UNMutableNotificationContent *content = [UNMutableNotificationContent new];
    content.title = title;
    content.body = body;
    content.sound = [UNNotificationSound defaultSound];
    UNNotificationRequest *request = [UNNotificationRequest requestWithIdentifier:identifier content:content trigger:nil];
    [[UNUserNotificationCenter currentNotificationCenter] addNotificationRequest:request withCompletionHandler:nil];
}

- (void)locationManager:(CLLocationManager *)manager didEnterRegion:(CLRegion *)region
{
    if (QuietNow()) return;
    NSString *saved = [Prefs() stringForKey:[@"hololoco.place." stringByAppendingString:region.identifier]];
    if (saved == nil) return;
    NSString *shownKey = [@"hololoco.shown." stringByAppendingString:region.identifier];
    NSTimeInterval now = [[NSDate date] timeIntervalSince1970];
    if (now - [Prefs() doubleForKey:shownKey] < PlaceQuiet) return;
    [Prefs() setDouble:now forKey:shownKey];
    NSArray<NSString *> *parts = [saved componentsSeparatedByString:@"\n"];
    Show(region.identifier, parts[0], parts.count > 1 ? parts[1] : @"");
}

- (void)scheduleDeals
{
    if (@available(iOS 13.0, *)) {
        BGAppRefreshTaskRequest *request = [[BGAppRefreshTaskRequest alloc] initWithIdentifier:DealsTask];
        request.earliestBeginDate = [NSDate dateWithTimeIntervalSinceNow:4 * 3600];
        [[BGTaskScheduler sharedScheduler] submitTaskRequest:request error:nil];
    }
}

- (void)checkDeals:(BGAppRefreshTask *)task API_AVAILABLE(ios(13.0))
{
    [self scheduleDeals];
    NSString *url = [Prefs() stringForKey:@"hololoco.url"], *key = [Prefs() stringForKey:@"hololoco.key"];
    CLLocation *here = self.manager.location;
    if (url == nil || key == nil || here == nil || QuietNow() || ![Prefs() boolForKey:@"hololoco.alerts"]) {
        [task setTaskCompletedWithSuccess:YES];
        return;
    }
    // About a kilometre: all Hololoco ever learns of where you are from this.
    double lat = round(here.coordinate.latitude * 100) / 100, lng = round(here.coordinate.longitude * 100) / 100;
    NSMutableDictionary *body = [@{ @"lat": @(lat), @"lng": @(lng) } mutableCopy];
    NSString *since = [Prefs() stringForKey:@"hololoco.since"];
    if (since) body[@"since"] = since;
    NSMutableURLRequest *request = [NSMutableURLRequest requestWithURL:[NSURL URLWithString:[url stringByAppendingString:@"/rest/v1/rpc/deals_near"]]];
    request.HTTPMethod = @"POST";
    [request setValue:key forHTTPHeaderField:@"apikey"];
    [request setValue:@"application/json" forHTTPHeaderField:@"Content-Type"];
    request.HTTPBody = [NSJSONSerialization dataWithJSONObject:body options:0 error:nil];
    NSISO8601DateFormatter *iso = [NSISO8601DateFormatter new];
    NSString *checked = [iso stringFromDate:[NSDate date]];
    NSURLSessionDataTask *call = [[NSURLSession sharedSession] dataTaskWithRequest:request
        completionHandler:^(NSData *data, NSURLResponse *response, NSError *error) {
        NSArray *deals = data ? [NSJSONSerialization JSONObjectWithData:data options:0 error:nil] : nil;
        if (![deals isKindOfClass:[NSArray class]]) {
            [task setTaskCompletedWithSuccess:NO];
            return;
        }
        NSMutableSet *seen = [NSMutableSet setWithArray:[Prefs() arrayForKey:@"hololoco.seen"] ?: @[]];
        NSMutableArray *fresh = [NSMutableArray array];
        for (NSDictionary *d in deals)
            if ([d isKindOfClass:[NSDictionary class]] && d[@"id"] && ![seen containsObject:d[@"id"]]) {
                [seen addObject:d[@"id"]];
                [fresh addObject:d];
            }
        if (seen.count > 300) [seen removeAllObjects];
        [Prefs() setObject:seen.allObjects forKey:@"hololoco.seen"];
        [Prefs() setObject:checked forKey:@"hololoco.since"];
        if (fresh.count > 0) {
            NSDictionary *d = fresh[0];
            NSString *what = [d[@"savings"] isKindOfClass:[NSString class]] ? d[@"savings"] : d[@"title"];
            NSString *title = fresh.count == 1 ? [NSString stringWithFormat:@"New near you: %@", what]
                                               : [NSString stringWithFormat:@"%lu new deals near you", (unsigned long)fresh.count];
            NSString *text = fresh.count == 1 ? [NSString stringWithFormat:@"At %@. Open Hololoco to find it.", d[@"business"]]
                : [NSString stringWithFormat:@"%@ at %@, and more. Open Hololoco to find them.", what, d[@"business"]];
            Show(@"hololoco.deals", title, text);
        }
        [task setTaskCompletedWithSuccess:YES];
    }];
    task.expirationHandler = ^{ [call cancel]; };
    [call resume];
}

@end

static NSString *Str(const char *s) { return s ? [NSString stringWithUTF8String:s] : @""; }

extern "C" {

void HololocoAlertsConfigure(const char *url, const char *key)
{
    [Prefs() setObject:Str(url) forKey:@"hololoco.url"];
    [Prefs() setObject:Str(key) forKey:@"hololoco.key"];
    [Prefs() setBool:YES forKey:@"hololoco.alerts"];
    [[HololocoAlerts shared] scheduleDeals];
}

void HololocoAlertsRequest()
{
    [[UNUserNotificationCenter currentNotificationCenter]
        requestAuthorizationWithOptions:(UNAuthorizationOptionAlert | UNAuthorizationOptionSound)
                      completionHandler:^(BOOL granted, NSError *error) {}];
    [[HololocoAlerts shared].manager requestAlwaysAuthorization];
    [[HololocoAlerts shared] scheduleDeals];
}

void HololocoAlertsSetPlaces(const char *json)
{
    CLLocationManager *manager = [HololocoAlerts shared].manager;
    for (CLRegion *region in manager.monitoredRegions) [manager stopMonitoringForRegion:region];
    for (NSString *key in [[Prefs() dictionaryRepresentation] allKeys])
        if ([key hasPrefix:@"hololoco.place."]) [Prefs() removeObjectForKey:key];
    NSArray *places = [NSJSONSerialization JSONObjectWithData:[Str(json) dataUsingEncoding:NSUTF8StringEncoding] options:0 error:nil];
    if (![places isKindOfClass:[NSArray class]] || ![CLLocationManager isMonitoringAvailableForClass:[CLCircularRegion class]]) return;
    NSUInteger n = 0;
    for (NSDictionary *p in places) {
        if (n++ >= 20) break; // iOS watches at most 20 places for an app
        CLLocationCoordinate2D at = CLLocationCoordinate2DMake([p[@"lat"] doubleValue], [p[@"lng"] doubleValue]);
        CLCircularRegion *region = [[CLCircularRegion alloc] initWithCenter:at radius:Radius identifier:p[@"id"]];
        region.notifyOnEntry = YES;
        region.notifyOnExit = NO;
        [Prefs() setObject:[NSString stringWithFormat:@"%@\n%@", p[@"title"] ?: @"", p[@"text"] ?: @""]
                    forKey:[@"hololoco.place." stringByAppendingString:p[@"id"]]];
        [manager startMonitoringForRegion:region];
    }
}

void HololocoAlertsStop()
{
    CLLocationManager *manager = [HololocoAlerts shared].manager;
    for (CLRegion *region in manager.monitoredRegions) [manager stopMonitoringForRegion:region];
    [Prefs() setBool:NO forKey:@"hololoco.alerts"];
    if (@available(iOS 13.0, *)) [[BGTaskScheduler sharedScheduler] cancelTaskRequestWithIdentifier:DealsTask];
}

bool HololocoAlertsAllowed()
{
    CLAuthorizationStatus status;
    if (@available(iOS 14.0, *)) status = [HololocoAlerts shared].manager.authorizationStatus;
    else status = [CLLocationManager authorizationStatus];
    return status == kCLAuthorizationStatusAuthorizedAlways;
}

/// The last location came from a simulator or a spoofing tool (iOS 15+); false when unknown.
bool HololocoLocationMocked()
{
    if (@available(iOS 15.0, *)) {
        CLLocation *here = [HololocoAlerts shared].manager.location;
        return here.sourceInformation != nil && here.sourceInformation.isSimulatedBySoftware;
    }
    return false;
}

/// The share sheet with a short message and its link.
void HololocoShareText(const char *text)
{
    NSString *message = Str(text);
    dispatch_async(dispatch_get_main_queue(), ^{
        UIViewController *top = UnityGetGLViewController();
        UIActivityViewController *share = [[UIActivityViewController alloc] initWithActivityItems:@[ message ]
                                                                            applicationActivities:nil];
        share.popoverPresentationController.sourceView = top.view;
        share.popoverPresentationController.sourceRect = CGRectMake(top.view.bounds.size.width / 2, top.view.bounds.size.height, 1, 1);
        [top presentViewController:share animated:YES completion:nil];
    });
}

/// Saves the picture to Photos, then offers the share sheet.
void HololocoSharePhoto(const char *path)
{
    UIImage *image = [UIImage imageWithContentsOfFile:Str(path)];
    if (image == nil) return;
    UIImageWriteToSavedPhotosAlbum(image, nil, nil, nil);
    dispatch_async(dispatch_get_main_queue(), ^{
        UIViewController *top = UnityGetGLViewController();
        UIActivityViewController *share = [[UIActivityViewController alloc] initWithActivityItems:@[ image, @"Found on Hololoco" ]
                                                                            applicationActivities:nil];
        share.popoverPresentationController.sourceView = top.view;
        share.popoverPresentationController.sourceRect = CGRectMake(top.view.bounds.size.width / 2, top.view.bounds.size.height, 1, 1);
        [top presentViewController:share animated:YES completion:nil];
    });
}

}
