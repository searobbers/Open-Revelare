#import <Contacts/Contacts.h>
#import <MapKit/MapKit.h>

using SearchCompletion = void (*)(void* context, const char* json);

extern "C" __attribute__((visibility("default")))
void orwm_search_addresses(const char* query, void* context, SearchCompletion complete)
{
    @autoreleasepool {
        NSString* text = [NSString stringWithUTF8String:query];
        dispatch_async(dispatch_get_main_queue(), ^{
            MKLocalSearchRequest* request = [[MKLocalSearchRequest alloc] init];
            request.naturalLanguageQuery = text;
            MKLocalSearch* search = [[MKLocalSearch alloc] initWithRequest:request];
            [search startWithCompletionHandler:^(MKLocalSearchResponse* response, NSError* error) {
                // The search object must outlive the async request.
                (void)search;
                if (error && !([error.domain isEqualToString:MKErrorDomain] && error.code == MKErrorPlacemarkNotFound)) {
                    complete(context, nullptr);
                    return;
                }
                NSMutableArray* results = [[NSMutableArray alloc] init];
                for (MKMapItem* item in response.mapItems) {
                    CNPostalAddress* postal = item.placemark.postalAddress;
                    NSString* address = postal ? [CNPostalAddressFormatter stringFromPostalAddress:postal
                        style:CNPostalAddressFormatterStyleMailingAddress] : item.placemark.title;
                    address = [[address componentsSeparatedByCharactersInSet:NSCharacterSet.newlineCharacterSet]
                        componentsJoinedByString:@" "];
                    NSString* name = item.name.length ? item.name : address;
                    if (!name.length) continue;
                    [results addObject:@{@"Name": name, @"Address": address ?: @""}];
                    if (results.count == 12) break;
                }
                NSData* data = [NSJSONSerialization dataWithJSONObject:results options:0 error:nil];
                NSString* json = [[NSString alloc] initWithData:data encoding:NSUTF8StringEncoding];
                complete(context, json.UTF8String);
            }];
        });
    }
}
