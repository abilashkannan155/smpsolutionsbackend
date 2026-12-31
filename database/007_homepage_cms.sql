-- Seed the complete homepage as the first published, database-owned CMS document.
-- Administrators can replace this document through the protected content-management API.
INSERT INTO content_pages (slug, title, content_json, is_published)
VALUES (
 'homepage',
 'SMP Solutions & Retreats — Homepage',
 $homepage$
{
  "schemaVersion": 1,
  "brand": {
    "name": "SMP Solutions & Retreats",
    "tagline": "All Services at One Place.",
    "contactPerson": "Mr. SAJU M P",
    "logoUrl": "/smp-brand.svg",
    "footerDescription": "SMP Solutions & Retreats brings together multiple services designed to make everyday requirements, business needs and travel experiences easier to manage.",
    "phones": ["9847158598", "9847258598"],
    "emails": ["smpsolutions4all@gmail.com", "smpretreats4you@gmail.com"]
  },
  "labels": {
    "learnMore": "Discover more",
    "exploreServices": "Explore services",
    "visualInspiration": "Visual inspiration",
    "sendEnquiry": "Send an enquiry",
    "call": "Call us",
    "whatsapp": "Message on WhatsApp",
    "email": "Email us",
    "scroll": "Scroll to discover",
    "headerCta": "Let’s talk",
    "footerExplore": "Explore",
    "footerContact": "Get in touch",
    "footerRights": "All rights reserved.",
    "footerPrivacy": "Privacy",
    "footerTerms": "Terms",
    "viewAll": "View all",
    "footerServices": "Services",
    "navigationLabel": "Primary navigation",
    "skipNavigation": "Skip to content",
    "openMenu": "Open menu",
    "closeMenu": "Close menu",
    "openContact": "Open contact options",
    "closeContact": "Close contact options"
  },
  "navigation": [
    {"label":{"en":"Home","ml":"ഹോം"},"href":"/","visible":true,"order":10},
    {"label":{"en":"About","ml":"ഞങ്ങളെക്കുറിച്ച്"},"href":"/about","visible":true,"order":20},
    {"label":{"en":"Services","ml":"സേവനങ്ങൾ"},"href":"/services","visible":true,"order":30},
    {"label":{"en":"Gallery","ml":"ഗാലറി"},"href":"/gallery","visible":true,"order":40},
    {"label":{"en":"Contact","ml":"ബന്ധപ്പെടുക"},"href":"/contact","visible":true,"order":50}
  ],
  "sections": [
    {
      "id": "top",
      "type": "hero",
      "visible": true,
      "order": 10,
      "layout": "split",
      "eyebrow": {"en":"SMP Solutions & Retreats","ml":"എസ്.എം.പി സൊല്യൂഷൻസ് & റിട്രീറ്റ്സ്"},
      "title": {"en":"One destination.\nEndless possibilities.","ml":"ഒരു ലക്ഷ്യം.\nഅനന്തമായ സാധ്യതകൾ."},
      "body": {"en":"Your trusted partner for professional services, digital solutions, travel experiences and hospitality — all under one roof.","ml":"പ്രൊഫഷണൽ സേവനങ്ങൾ, ഡിജിറ്റൽ പരിഹാരങ്ങൾ, യാത്രാനുഭവങ്ങൾ, ആതിഥ്യം എന്നിവയ്ക്കായി നിങ്ങളുടെ വിശ്വസ്ത പങ്കാളി — എല്ലാം ഒരിടത്ത്."},
      "primaryLabel": {"en":"Discover our services","ml":"ഞങ്ങളുടെ സേവനങ്ങൾ അറിയുക"},
      "primaryHref": "#services",
      "secondaryLabel": {"en":"Let's talk","ml":"സംസാരിക്കാം"},
      "secondaryHref": "#contact",
      "image": {"url":"https://images.unsplash.com/photo-1500375592092-40eb2168fd21?auto=format&fit=crop&w=2200&q=85","alt":"Kerala-inspired tropical water landscape"},
      "secondaryImage": {"url":"https://images.unsplash.com/photo-1500530855697-b586d89ba3ee?auto=format&fit=crop&w=1200&q=85","alt":"Scenic destination landscape","title":"Make room for the journey","caption":"Discover something memorable"},
      "backgroundColor":"#071b2a","textColor":"#f7fafc","accentColor":"#55c9b8","overlayOpacity":55
    },
    {
      "id":"about","type":"intro","visible":true,"order":20,"layout":"split",
      "eyebrow":{"en":"A world of services, brought closer","ml":"വിവിധ സേവനങ്ങൾ, കൂടുതൽ അടുത്ത്"},
      "title":{"en":"More than a service provider.\nYour partner for everyday possibilities.","ml":"ഒരു സേവനദാതാവിനപ്പുറം.\nദൈനംദിന സാധ്യതകളുടെ പങ്കാളി."},
      "body":{"en":"SMP Solutions & Retreats brings together multiple services designed to make everyday requirements, business needs and travel experiences easier to manage.","ml":"ദൈനംദിന ആവശ്യങ്ങൾ, ബിസിനസ് ആവശ്യങ്ങൾ, യാത്രാനുഭവങ്ങൾ എന്നിവ എളുപ്പമാക്കാൻ വിവിധ സേവനങ്ങൾ SMP Solutions & Retreats ഒരുമിച്ച് കൊണ്ടുവരുന്നു."},
      "primaryLabel":{"en":"Explore services","ml":"സേവനങ്ങൾ കാണുക"},"primaryHref":"#services",
      "image":{"url":"https://images.unsplash.com/photo-1600210492486-724fe5c67fb0?auto=format&fit=crop&w=1200&q=85","alt":"Contemporary welcoming interior"},
      "backgroundColor":"#f2f6f5","textColor":"#102333","accentColor":"#176b73","overlayOpacity":20
    },
    {
      "id":"services","type":"services","visible":true,"order":30,"layout":"editorial",
      "eyebrow":{"en":"A little of everything, thoughtfully brought together","ml":"ശ്രദ്ധയോടെ ഒരുമിപ്പിച്ച വിവിധ സേവനങ്ങൾ"},
      "title":{"en":"All services at one place.","ml":"എല്ലാ സേവനങ്ങളും ഒരിടത്ത്."},
      "body":{"en":"Explore ten service areas, from everyday essentials and business support to travel and hospitality.","ml":"ദൈനംദിന ആവശ്യങ്ങളും ബിസിനസ് സഹായവും മുതൽ യാത്രയും ആതിഥ്യവും വരെ പത്ത് സേവന മേഖലകൾ അറിയൂ."},
      "backgroundColor":"#ffffff","textColor":"#102333","accentColor":"#167b80","overlayOpacity":20
    },
    {
      "id":"hospitality","type":"hospitality","visible":true,"order":40,"layout":"split",
      "eyebrow":{"en":"Make room for the journey","ml":"യാത്രയ്ക്കായി ഇടം കണ്ടെത്തൂ"},
      "title":{"en":"Find your next escape.","ml":"അടുത്ത യാത്ര കണ്ടെത്തൂ."},
      "body":{"en":"Explore resorts, homestays, houseboats, tree houses, villas and rooms through SMP's hospitality and accommodation services.","ml":"SMP-യുടെ താമസ, ആതിഥ്യ സേവനങ്ങളിലൂടെ റിസോർട്ടുകൾ, ഹോംസ്റ്റേകൾ, ഹൗസ്‌ബോട്ടുകൾ, ട്രീ ഹൗസുകൾ, വില്ലകൾ, മുറികൾ എന്നിവ അറിയൂ."},
      "tags":[{"en":"Resorts","ml":"റിസോർട്ടുകൾ"},{"en":"Homestays","ml":"ഹോംസ്റ്റേകൾ"},{"en":"Houseboats","ml":"ഹൗസ്‌ബോട്ടുകൾ"},{"en":"Tree Houses","ml":"ട്രീ ഹൗസുകൾ"},{"en":"Villas","ml":"വില്ലകൾ"},{"en":"Rooms","ml":"മുറികൾ"}],
      "primaryLabel":{"en":"Discover more","ml":"കൂടുതൽ അറിയുക"},"primaryHref":"/services/hospitality-accommodation",
      "image":{"url":"https://images.unsplash.com/photo-1600607687939-ce8a6c25118c?auto=format&fit=crop&w=1400&q=85","alt":"Hospitality interior with natural materials"},
      "backgroundColor":"#145a65","textColor":"#f7fafc","accentColor":"#63d4c1","overlayOpacity":30
    },
    {
      "id":"reasons","type":"reasons","visible":true,"order":50,"layout":"editorial",
      "eyebrow":{"en":"The SMP approach","ml":"SMP സമീപനം"},
      "title":{"en":"Useful, welcoming, considered.","ml":"ഉപകാരപ്രദം, സൗഹൃദപരം, ശ്രദ്ധാപൂർവ്വം."},
      "items":[
        {"title":{"en":"Multiple Services Under One Roof","ml":"ഒരിടത്ത് നിരവധി സേവനങ്ങൾ"},"body":{"en":"Professional, everyday and travel services brought together in one place.","ml":"പ്രൊഫഷണൽ, ദൈനംദിന, യാത്രാ സേവനങ്ങൾ ഒരിടത്ത്."}},
        {"title":{"en":"Friendly Customer Assistance","ml":"സൗഹൃദപരമായ ഉപഭോക്തൃ സഹായം"},"body":{"en":"A welcoming conversation helps you get started with confidence.","ml":"സൗഹൃദപരമായ സംഭാഷണം ആത്മവിശ്വാസത്തോടെ തുടക്കം കുറിക്കാൻ സഹായിക്കുന്നു."}},
        {"title":{"en":"Convenient Communication","ml":"സൗകര്യപ്രദമായ ആശയവിനിമയം"},"body":{"en":"Reach SMP by phone, email or WhatsApp using the contact option that suits you.","ml":"നിങ്ങൾക്ക് അനുയോജ്യമായ ഫോൺ, ഇമെയിൽ അല്ലെങ്കിൽ WhatsApp വഴി SMP-യെ ബന്ധപ്പെടാം."}},
        {"title":{"en":"Professional Service Coordination","ml":"പ്രൊഫഷണൽ സേവന ഏകോപനം"},"body":{"en":"Discuss your requirements and receive support with the next step.","ml":"നിങ്ങളുടെ ആവശ്യങ്ങൾ ചർച്ച ചെയ്ത് അടുത്ത ഘട്ടത്തിൽ സഹായം നേടൂ."}}
      ],
      "backgroundColor":"#f2f6f5","textColor":"#102333","accentColor":"#c6a36a","overlayOpacity":20
    },
    {
      "id":"process","type":"process","visible":true,"order":60,"layout":"editorial",
      "eyebrow":{"en":"How our services work","ml":"ഞങ്ങളുടെ സേവനങ്ങൾ എങ്ങനെ പ്രവർത്തിക്കുന്നു"},
      "title":{"en":"A clear way to get started.","ml":"തുടങ്ങാൻ വ്യക്തമായ വഴി."},
      "items":[
        {"title":{"en":"Choose Your Service","ml":"സേവനം തിരഞ്ഞെടുക്കുക"},"body":{"en":"Browse the service areas and choose the one that matches your need.","ml":"സേവന മേഖലകൾ പരിശോധിച്ച് നിങ്ങളുടെ ആവശ്യത്തിന് അനുയോജ്യമായത് തിരഞ്ഞെടുക്കൂ."}},
        {"title":{"en":"Contact SMP","ml":"SMP-യെ ബന്ധപ്പെടുക"},"body":{"en":"Call, message or email using the contact details on this page.","ml":"ഈ പേജിലെ ഫോൺ, സന്ദേശം അല്ലെങ്കിൽ ഇമെയിൽ വിവരങ്ങൾ ഉപയോഗിക്കുക."}},
        {"title":{"en":"Discuss Your Requirements","ml":"ആവശ്യങ്ങൾ ചർച്ച ചെയ്യുക"},"body":{"en":"Share what you need and ask about the next steps.","ml":"നിങ്ങളുടെ ആവശ്യം പങ്കുവെച്ച് അടുത്ത ഘട്ടങ്ങൾ ചോദിക്കൂ."}},
        {"title":{"en":"Receive Service Assistance","ml":"സേവന സഹായം നേടുക"},"body":{"en":"Get help discussing the relevant service and a clear way forward.","ml":"ബന്ധപ്പെട്ട സേവനം ചർച്ച ചെയ്യാനും മുന്നോട്ട് പോകാനും സഹായം നേടൂ."}}
      ],
      "backgroundColor":"#ffffff","textColor":"#102333","accentColor":"#167b80","overlayOpacity":20
    },
    {
      "id":"gallery","type":"gallery","visible":true,"order":70,"layout":"editorial",
      "eyebrow":{"en":"A sense of place","ml":"സ്ഥലങ്ങളുടെ മനോഹാരിത"},
      "title":{"en":"For the moments along the way.","ml":"യാത്രയിലെ മനോഹര നിമിഷങ്ങൾ."},
      "body":{"en":"A visual collection inspired by travel, hospitality and the details that stay with us.","ml":"യാത്ര, ആതിഥ്യം, മനസ്സിൽ നിലനിൽക്കുന്ന നിമിഷങ്ങൾ എന്നിവയിൽ നിന്ന് പ്രചോദനം ഉൾക്കൊണ്ട ചിത്രശേഖരം."},
      "images":[
        {"url":"https://images.unsplash.com/photo-1500375592092-40eb2168fd21?auto=format&fit=crop&w=1400&q=85","alt":"Tropical Kerala-inspired backwater landscape"},
        {"url":"https://images.unsplash.com/photo-1500530855697-b586d89ba3ee?auto=format&fit=crop&w=1000&q=85","alt":"Palm-lined destination landscape"},
        {"url":"https://images.unsplash.com/photo-1600210492486-724fe5c67fb0?auto=format&fit=crop&w=1000&q=85","alt":"Welcoming hospitality interior"}
      ],
      "backgroundColor":"#f2f6f5","textColor":"#102333","accentColor":"#167b80","overlayOpacity":20
    },
    {
      "id":"contact","type":"contact","visible":true,"order":80,
      "eyebrow":{"en":"The next step starts here","ml":"അടുത്ത ഘട്ടം ഇവിടെ തുടങ്ങുന്നു"},
      "title":{"en":"Your next requirement starts here.","ml":"നിങ്ങളുടെ അടുത്ത ആവശ്യം ഇവിടെ തുടങ്ങുന്നു."},
      "body":{"en":"Tell us a little about what you need. We would be glad to hear from you.","ml":"നിങ്ങൾക്ക് എന്താണ് ആവശ്യമെന്ന് ഞങ്ങളോട് പറയൂ. നിങ്ങളിൽ നിന്ന് കേൾക്കാൻ സന്തോഷമുണ്ട്."},
      "contactPersonLabel":"Contact person",
      "backgroundColor":"#071b2a","textColor":"#f7fafc","accentColor":"#55c9b8","overlayOpacity":20
    }
  ]
}
$homepage$::jsonb,
 true
)
ON CONFLICT (slug) DO NOTHING;
