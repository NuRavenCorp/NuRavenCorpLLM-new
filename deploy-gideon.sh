#!/bin/bash
# Deploy Gideon UI to Cloudflare
# Usage: ./deploy-gideon.sh [production]

set -e

ENVIRONMENT=${1:-staging}
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
CLIENT_DIR="$SCRIPT_DIR/nuravencorpllm.client"
WORKER_DIR="$SCRIPT_DIR/cloudflare/gideon-ui"

echo "🚀 Deploying Gideon UI to $ENVIRONMENT"
echo ""

# Step 1: Build the client
echo "📦 Building client..."
cd "$CLIENT_DIR"
npm install
npm run build
echo "✓ Client built successfully"
echo ""

# Step 2: Deploy to Cloudflare
echo "☁️  Deploying to Cloudflare..."
cd "$WORKER_DIR"

if [ "$ENVIRONMENT" = "production" ]; then
    wrangler deploy --env production
else
    wrangler deploy
fi

echo "✓ Cloudflare deployment complete"
echo ""

# Step 3: Verify deployment
echo "🔍 Verifying deployment..."
sleep 2

if command -v curl &> /dev/null; then
    if curl -s -I "https://gideon.wiseraven.org/" | grep -q "200"; then
        echo "✓ Gideon UI is live at https://gideon.wiseraven.org/"
    else
        echo "⚠️  Could not verify deployment. Check Cloudflare dashboard."
    fi
else
    echo "ℹ️  Deployment complete. Visit https://gideon.wiseraven.org/ to verify"
fi

echo ""
echo "✅ Deployment successful!"
