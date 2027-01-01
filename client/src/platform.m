#import <AppKit/AppKit.h>
#import <SystemConfiguration/SystemConfiguration.h>
#import <WebKit/WebKit.h>

// The webview can request the dialog but cannot select deletion of user data.
int pilite_confirm_uninstall(int language) {
    if (!NSThread.isMainThread) {
        __block int choice = 0;
        dispatch_sync(dispatch_get_main_queue(), ^{ choice = pilite_confirm_uninstall(language); });
        return choice;
    }
    NSString *bundle = NSBundle.mainBundle.bundleIdentifier;
    if (!bundle || [NSRunningApplication runningApplicationsWithBundleIdentifier:bundle].count > 1) return -1;
    NSAlert *alert = [[NSAlert alloc] init];
    alert.alertStyle = NSAlertStyleWarning;
    alert.messageText = @[@"卸载 PiLite？", @"Uninstall PiLite?", @"解除安裝 PiLite？"][language];
    alert.informativeText = @[
        @"退出后将应用移入废纸篓。默认保留数据，项目、自选数据目录和 ~/.pi 不受影响。勾选清理后会移走本机默认对话、独立工作区、插件和设置，并永久删除设置密钥。",
        @"PiLite will quit and move to the Trash. Data is kept by default. Projects, custom storage and ~/.pi are not removed. Optional cleanup moves default chats, workspaces, plugins and settings to the Trash and permanently deletes the settings key.",
        @"結束後將應用程式移到垃圾桶。預設保留資料，不影響專案、自選資料目錄和 ~/.pi。勾選清理後會移走預設對話、獨立工作區、外掛和設定，並永久刪除設定金鑰。"
    ][language];
    alert.showsSuppressionButton = YES;
    alert.suppressionButton.title = @[@"同时清理本机数据和设置密钥", @"Also remove local data and the settings key", @"同時清理本機資料和設定金鑰"][language];
    alert.suppressionButton.state = NSControlStateValueOff;
    [alert addButtonWithTitle:@[@"取消", @"Cancel", @"取消"][language]];
    [alert addButtonWithTitle:@[@"移入废纸篓", @"Move to Trash", @"移到垃圾桶"][language]];
    if ([alert runModal] != NSAlertSecondButtonReturn) return 0;
    return alert.suppressionButton.state == NSControlStateValueOn ? 2 : 1;
}

// The Tauri event loop is already exiting, so don't enqueue a new WebView dialog.
void pilite_install_error(const char *message) {
    @autoreleasepool {
        NSAlert *alert = [[NSAlert alloc] init];
        alert.alertStyle = NSAlertStyleWarning;
        alert.messageText = @"PiLite";
        alert.informativeText = [NSString stringWithUTF8String:message];
        [alert runModal];
    }
}

// Read the effective manual HTTP(S) routes, without launching scutil or fetching PAC scripts.
char *pilite_proxy_settings(void) {
    @autoreleasepool {
        NSDictionary *all = CFBridgingRelease(SCDynamicStoreCopyProxies(NULL));
        if (!all) return NULL;
        NSArray *keys = @[@"HTTPEnable", @"HTTPProxy", @"HTTPPort", @"HTTPSEnable",
                          @"HTTPSProxy", @"HTTPSPort", @"ExceptionsList"];
        NSDictionary *routes = [all dictionaryWithValuesForKeys:keys];
        NSData *data = [NSJSONSerialization dataWithJSONObject:routes options:0 error:nil];
        NSString *json = [[NSString alloc] initWithData:data encoding:NSUTF8StringEncoding];
        return json ? strdup(json.UTF8String) : NULL;
    }
}

// Use the store of the actual WKWebView, not a directory inferred from a URL.
void pilite_clear_web_cache(void *handle, void *ctx, void (*done)(void *)) {
    WKWebView *view = (__bridge WKWebView *)handle;
    NSSet *types = [NSSet setWithObjects:WKWebsiteDataTypeDiskCache, WKWebsiteDataTypeMemoryCache, nil];
    [view.configuration.websiteDataStore removeDataOfTypes:types modifiedSince:NSDate.distantPast
        completionHandler:^{ done(ctx); }];
}
