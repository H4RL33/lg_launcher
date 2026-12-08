# Community hubs, profiles, and reviews

## Approach

Community Hub, individual posts, the post composer, and player profiles become destinations in the existing launcher shell. Back and Forward restore the selected game or profile and the previous scroll position. Existing Game Details actions and screenshot notifications open the corresponding destination. Pages reuse launcher cards, avatars, menus, and shelf navigation.

The shared catalogue assigns a stable Loosey game ID to each game. A Steam App ID uniquely links to a canonical game when present. A local library entry can also store a user-confirmed Loosey game ID. Catalogue searches return titles, aliases, platforms, and release years to help users confirm a match. If there is no suitable entry, a signed-in user can submit a game for human approval. Reviewers can approve a new entry, resolve the submission to an existing one, or reject it. Duplicate submissions can resolve to the same game while retaining the submission status for each requester. Pending requests have no public hub.

Steam-only hubs would require less migration but leave unmatched games without a destination. Immediate user-created hubs would reduce the time to first post but make duplicates public before someone can resolve them. The chosen approval flow keeps one shared identity for different store editions and leaves room to add store identifiers later. Existing Steam hubs and screenshot links retain their destinations when they are mapped to Loosey game IDs.

## Hub and post composer

At desktop widths the feed takes the left side, with two or three columns of variable-height cards as space allows. A right-side panel has the game banner, logo, description, release date, Steam review summary where available, and a separately labelled Loosey review summary. Narrow layouts stack the game information and feed and reduce the feed to one column when needed. Keyboard traversal follows feed order across columns.

The composer offers four post types.

| Type | Content |
| --- | --- |
| Text | Title, body, and an optional thumbnail. |
| Gallery | Title, optional text, and an ordered set of images with previous and next actions. |
| Poll | Title, optional context, and answer choices. A signed-in viewer can vote once and see aggregate results. |
| Review | Title, review text, verdict, and independently optional context fields. |

Post detail contains the full content and its comment thread. Existing screenshot posts open as single-image gallery posts. Existing visibility, owner actions, and friend notification behaviour carry over. Gallery media is loaded on demand. A failed publish keeps the draft available and removes abandoned uploads from account storage.

## Review posts and history

A game has at most one active review per account. Authors can edit their review from the post or their profile. Every successful edit appends a revision in the same transaction that advances the current revision. A stale editor reloads the latest revision before it can replace it. Reviews use **Recommended**, **Mixed**, or **Not Recommended**. The Loosey summary counts the latest verdict from each visible public review and shows the three verdict counts and total review count. Resaving a review or adding playtime does not add a vote to that summary.

Every revision independently stores its timestamp, title, review text, verdict, and the optional data the author chose to publish at that point.

| Optional field | Saved with the revision | Current review |
| --- | --- | --- |
| System specs | The previewed specs the author selected, such as CPU, GPU, and RAM | Shows the latest revision's values |
| Game source | The store or source entered by the author | Shows the latest revision's value |
| Playtime at review | The launcher-tracked total when the revision is submitted | Shows the latest revision's snapshot |
| Current playtime | The published current total at submission, if enabled for that revision | Shows the latest synced total and when it was updated |

Current playtime is opt-in per review and has its own publication setting. The launcher can sync the tracked total at a bounded interval while playing and when the session ends, retrying a pending update once online. Sync updates the live total without editing the review or creating a revision. Historical snapshots stay fixed. Playtime is labelled as tracked by Loosey Launcher. Enabling review playtime does not publish a game library or change friends activity sharing.

History follows the review's current audience. An author can explicitly withdraw a previously shared optional field from public history while retaining the rest of each revision. Turning off live sync hides the current total. It leaves earlier values visible where the author continues to share historical playtime. Hardware shares only the values shown in the review composer, with no device identifiers.

## Images and storage

Transcode standard post images to AVIF at encoder quality 80, preserving the local source. Strip embedded metadata and bound image count, dimensions, decoded size, and uploaded bytes. Keep HDR optional. A 10-bit HDR AVIF path requires an encode and decode check for colour primaries, transfer function, and visible highlight detail, plus a tone-mapped preview for SDR displays. Until it passes, the existing JPEG XR path can serve HDR derivatives and SDR AVIF can serve previews.

Use the existing account storage allowance for profile banners, post media, and retained user content. Reserve space when committing uploads and release it when the associated content is deleted. Keep attachment access subject to the post audience, including when requested from a profile or a notification.

## Profiles and sharing

Profile shows an avatar, username, optional banner, recently played games, community activity, and friends. The activity can show posts, comments, or poll participation. A poll activity entry never displays the selected answer. The account owner can edit their profile and open Social settings directly from the page.

Social settings control visibility per section for recent games, community activity, and friends. New sharing options default to private. Visibility checks run on the service for profiles, feed cards, post detail, revisions, and images. The activity feed never expands the audience of a post or discussion. Review playtime sharing and profile playtime sharing are independent.

## Implementation and verification

1. Add the canonical game catalogue, approval queue, and compatibility mapping for Steam hubs. Exercise duplicate submissions, approval, rejection, aliases, and existing screenshot access.
2. Introduce full-page hubs and post details. Build the composer, comments, galleries, and polls alongside storage and visibility checks. Verify navigating from Game Details and notifications at narrow, typical, and wide window sizes.
3. Add review revisions, aggregate verdicts, optional field sharing, and current-playtime sync. Verify author and viewer permissions, edit races, opt-outs, revision stability, and a live total that changes without appending a revision.
4. Add full-page profiles with audience settings and content that respects the current viewer. Verify friends changes, private data boundaries, and cross-links between posts and author profiles.

Verify changes on disposable profiles and a disposable service database before considering any hosted migration. Keep compatibility with the current client during the transition.
